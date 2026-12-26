using System.Data.Common;
using Karry.BuildingBlocks.Ledger;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Trust.Domain;
using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Tenancy;
using Npgsql;

namespace Karry.Modules.Trust.Infrastructure;

/// <summary>
/// Appends to <c>audit.ledger_entries</c> in the caller's transaction (US-P1-AUD-01). Per tenant: create the head row
/// if missing, lock it FOR UPDATE (writers of the same tenant queue here: gap-free sequence under concurrency),
/// chain the entries, update the head. Tenants are processed in a fixed order so two transactions never deadlock.
/// </summary>
internal sealed class PostgresLedgerWriter : ILedgerWriter
{
    public async Task AppendAsync(LedgerTransaction transaction, IReadOnlyList<LedgerRecord> records, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(records);
        // A long transaction (a tablet's batch) appends at its end: the head stays locked only for its last moment.
        if (LedgerDeferral.TryDefer(transaction.Transaction, transaction.UnitOfWorkTenant, records))
        {
            return;
        }

        foreach (var group in records.GroupBy(r => r.Tenant).OrderBy(g => g.Key.Value))
        {
            if (transaction.UnitOfWorkTenant is { } current && current != group.Key)
            {
                throw new InvalidOperationException("A unit of work cannot write another tenant's ledger.");
            }

            await AppendAsync(transaction, group, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>One tenant's records, chained to its head.</summary>
    private static async Task AppendAsync(LedgerTransaction transaction, IGrouping<TenantId, LedgerRecord> records, CancellationToken cancellationToken)
    {
        var tenant = records.Key;

        // RLS on the ledger: set the entry's tenant for the rest of this transaction (no-op when it is the unit
        // of work's tenant; required for platform work such as provisioning, which has none).
        await ExecuteAsync(transaction, TenantCommandInterceptor.SetLocalStatement(tenant.Value), cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(transaction,
            "INSERT INTO audit.ledger_heads (tenant_id, last_seq, last_hash) VALUES (@tenant, 0, @genesis) ON CONFLICT (tenant_id) DO NOTHING",
            cancellationToken, ("tenant", tenant.Value), ("genesis", LedgerHash.Genesis)).ConfigureAwait(false);

        var head = await LockHeadAsync(transaction, tenant, cancellationToken).ConfigureAwait(false);
        foreach (var record in records)
        {
            head = await AppendEntryAsync(transaction, head, record, cancellationToken).ConfigureAwait(false);
            if (record.Subject is { } subject)
            {
                await AppendSubjectAsync(transaction, (tenant, head.Sequence), subject, cancellationToken).ConfigureAwait(false);
            }
        }

        await ExecuteAsync(transaction,
            "UPDATE audit.ledger_heads SET last_seq = @seq, last_hash = @hash WHERE tenant_id = @tenant",
            cancellationToken, ("tenant", tenant.Value), ("seq", head.Sequence), ("hash", head.Hash)).ConfigureAwait(false);
    }

    /// <summary>The chain's head, locked until the transaction ends: other writers of the tenant wait here.</summary>
    private static async Task<ChainHead> LockHeadAsync(LedgerTransaction transaction, TenantId tenant, CancellationToken cancellationToken)
    {
        await using var command = Command(transaction,
            "SELECT last_seq, last_hash FROM audit.ledger_heads WHERE tenant_id = @tenant FOR UPDATE", ("tenant", tenant.Value));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Ledger head not visible after creation (row-level security misconfigured?).");
        }

        return new ChainHead(reader.GetInt64(0), reader.GetString(1));
    }

    /// <summary>Writes the entry after <paramref name="head"/>; the new head.</summary>
    private static async Task<ChainHead> AppendEntryAsync(LedgerTransaction transaction, ChainHead head, LedgerRecord record, CancellationToken cancellationToken)
    {
        var sequence = head.Sequence + 1;
        var payload = LedgerHash.CanonicalPayload(record.Payload);
        var payloadHash = LedgerHash.OfPayload(payload);
        var occurredAt = LedgerHash.ToStoragePrecision(record.OccurredAt);
        var entryHash = LedgerHash.OfEntry(new(head.Hash, record.Tenant, sequence), new(record.EventType, payloadHash, occurredAt));
        await ExecuteAsync(transaction,
            """
            INSERT INTO audit.ledger_entries (tenant_id, seq, event_id, event_type, occurred_at, payload, payload_hash, prev_hash, entry_hash)
            VALUES (@tenant, @seq, @event_id, @type, @occurred_at, @payload, @payload_hash, @prev_hash, @entry_hash)
            """,
            cancellationToken,
            ("tenant", record.Tenant.Value), ("seq", sequence), ("event_id", record.EventId), ("type", record.EventType),
            ("occurred_at", occurredAt), ("payload", payload), ("payload_hash", payloadHash), ("prev_hash", head.Hash),
            ("entry_hash", entryHash)).ConfigureAwait(false);
        return new ChainHead(sequence, entryHash);
    }

    /// <summary>
    /// What the entry is about, for the audit viewer's filters (ADR-0029 §1): derived, not hashed. An event without a
    /// site of its own takes its entity's latest known site (an asset's status change belongs to the asset's site), so
    /// site-scoped readers see it.
    /// </summary>
    private static Task AppendSubjectAsync(LedgerTransaction transaction, (TenantId Tenant, long Sequence) entry, AuditSubject subject, CancellationToken cancellationToken) =>
        ExecuteAsync(transaction,
            """
            INSERT INTO audit.ledger_subjects (tenant_id, seq, actor, entity_type, entity_id, site_id)
            VALUES (@tenant, @seq, @actor, @entity_type, @entity_id, COALESCE(@site_id, (
              SELECT s.site_id FROM audit.ledger_subjects s
              WHERE s.tenant_id = @tenant AND s.entity_type = @entity_type AND s.entity_id = @entity_id AND s.site_id IS NOT NULL
              ORDER BY s.seq DESC LIMIT 1)))
            """,
            cancellationToken,
            ("tenant", entry.Tenant.Value), ("seq", entry.Sequence), ("actor", (object?)subject.Actor ?? DBNull.Value),
            ("entity_type", subject.Entity), ("entity_id", (object?)subject.EntityId ?? DBNull.Value),
            ("site_id", (object?)subject.SiteId ?? DBNull.Value));

    private static async Task ExecuteAsync(LedgerTransaction transaction, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var command = Command(transaction, sql, parameters);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static DbCommand Command(LedgerTransaction transaction, string sql, params (string Name, object Value)[] parameters)
    {
        var command = transaction.Connection.CreateCommand();
        command.Transaction = transaction.Transaction;
        // Only constant SQL from this class reaches here; all values are bound parameters (the SET LOCAL value is a
        // .NET-formatted Guid, see TenantCommandInterceptor).
        command.CommandText = sql; // nosemgrep: csharp.lang.security.sqli.csharp-sqli.csharp-sqli
        foreach (var (name, value) in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter(name, value));
        }

        return command;
    }
}
