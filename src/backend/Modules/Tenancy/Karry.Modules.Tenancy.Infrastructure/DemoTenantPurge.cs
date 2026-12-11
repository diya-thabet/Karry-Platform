using System.Globalization;
using Npgsql;

namespace Karry.Modules.Tenancy.Infrastructure;

/// <summary>
/// Erases an expired demo company from the database (US-P3-GRW-01 AC2, ADR-0054): every row of every table that has a
/// <c>tenant_id</c>, then its catalogue row. It needs the schema owner's connection, which the running API and workers
/// never hold, and it refuses any company that is not a demo past its date. One transaction: all of it or none.
/// Row-level security is forced on the owner too, so the statements cannot reach another company's rows.
/// </summary>
public sealed class DemoTenantPurge(string ownerConnectionString, TimeProvider clock)
{
    private const string ForeignKeyViolation = "23503";
    private const int LockWaitSeconds = 5;

    /// <summary>The demo companies whose date has passed.</summary>
    public async Task<IReadOnlyList<Guid>> ExpiredAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand("SELECT id FROM tenancy.tenants WHERE demo_expires_at <= @now ORDER BY demo_expires_at", connection);
        command.Parameters.AddWithValue("now", clock.GetUtcNow());
        var expired = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            expired.Add(reader.GetGuid(0));
        }

        return expired;
    }

    /// <summary>Erases the company; false, with nothing touched, when it is not a demo past its date.</summary>
    public async Task<bool> PurgeAsync(Guid tenant, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (!await LockExpiredDemoAsync(connection, tenant, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        // Switching a trigger off locks its table against every company's writes until the commit, so the wait for
        // that lock is short (the caller tries again later) and only tables that have such a trigger are touched.
        await using (var wait = new NpgsqlCommand($"SET LOCAL lock_timeout = '{LockWaitSeconds}s'", connection))
        {
            await wait.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // The append-only triggers also refuse the owner: they are off only inside this transaction, so a failure puts
        // them back with everything else.
        var tables = await TenantTablesAsync(connection, cancellationToken).ConfigureAwait(false);
        var guarded = await GuardedTablesAsync(connection, tables, cancellationToken).ConfigureAwait(false);
        await SetTriggersAsync(connection, guarded, "DISABLE", cancellationToken).ConfigureAwait(false);
        await DeleteRowsAsync(transaction, tenant, tables, cancellationToken).ConfigureAwait(false);
        await SetTriggersAsync(connection, guarded, "ENABLE", cancellationToken).ConfigureAwait(false);
        await using (var catalogue = new NpgsqlCommand("DELETE FROM tenancy.tenants WHERE id = @company", connection))
        {
            catalogue.Parameters.AddWithValue("company", tenant);
            await catalogue.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(ownerConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <summary>Takes the company's catalogue row if it is an expired demo, and scopes the transaction to it.</summary>
    private async Task<bool> LockExpiredDemoAsync(NpgsqlConnection connection, Guid tenant, CancellationToken cancellationToken)
    {
        await using var scope = new NpgsqlCommand("SELECT set_config('app.tenant_id', @company, true)", connection);
        scope.Parameters.AddWithValue("company", tenant.ToString("D", CultureInfo.InvariantCulture));
        await scope.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await using var demo = new NpgsqlCommand("SELECT 1 FROM tenancy.tenants WHERE id = @company AND demo_expires_at <= @now FOR UPDATE", connection);
        demo.Parameters.AddWithValue("company", tenant);
        demo.Parameters.AddWithValue("now", clock.GetUtcNow());
        return await demo.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <summary>Every table of ours (owned by this role, not an extension's) with a <c>tenant_id</c>, as quoted names.</summary>
    private static async Task<List<string>> TenantTablesAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT format('%I.%I', n.nspname, c.relname)
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'tenant_id' AND NOT a.attisdropped
            WHERE c.relkind IN ('r', 'p') AND NOT c.relispartition AND c.relowner = current_user::regrole
            ORDER BY 1
            """,
            connection);
        var tables = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }

    /// <summary>Those of the tables that have a trigger of ours (the append-only ones); the quoted names, as given.</summary>
    private static async Task<List<string>> GuardedTablesAsync(NpgsqlConnection connection, List<string> tables, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT DISTINCT format('%I.%I', n.nspname, c.relname) FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE NOT t.tgisinternal", connection);
        var guarded = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            guarded.Add(reader.GetString(0));
        }

        return [.. tables.Where(guarded.Contains)];
    }

    private static async Task SetTriggersAsync(NpgsqlConnection connection, List<string> tables, string state, CancellationToken cancellationToken)
    {
        foreach (var table in tables)
        {
            // Table names come from the database's own catalogue, quoted by format(%I): no input reaches the text.
            await using var command = new NpgsqlCommand($"ALTER TABLE {table} {state} TRIGGER USER", connection); // nosemgrep: csharp.lang.security.sqli.csharp-sqli.csharp-sqli
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Deletes table by table; one still referenced by a foreign key is tried again once the others are empty.</summary>
    private static async Task DeleteRowsAsync(NpgsqlTransaction transaction, Guid tenant, List<string> tables, CancellationToken cancellationToken)
    {
        var pending = tables;
        while (pending.Count > 0)
        {
            var blocked = new List<string>();
            foreach (var table in pending)
            {
                if (!await TryDeleteAsync(transaction, tenant, table, cancellationToken).ConfigureAwait(false))
                {
                    blocked.Add(table);
                }
            }

            if (blocked.Count == pending.Count)
            {
                throw new InvalidOperationException($"These tables reference each other and cannot be emptied: {string.Join(", ", blocked)}.");
            }

            pending = blocked;
        }
    }

    private static async Task<bool> TryDeleteAsync(NpgsqlTransaction transaction, Guid tenant, string table, CancellationToken cancellationToken)
    {
        await transaction.SaveAsync("purge_table", cancellationToken).ConfigureAwait(false);
        try
        {
            await using var command = new NpgsqlCommand($"DELETE FROM {table} WHERE tenant_id = @company", transaction.Connection, transaction); // nosemgrep: csharp.lang.security.sqli.csharp-sqli.csharp-sqli
            command.Parameters.AddWithValue("company", tenant);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await transaction.ReleaseAsync("purge_table", cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (PostgresException ex) when (ex.SqlState == ForeignKeyViolation)
        {
            await transaction.RollbackAsync("purge_table", cancellationToken).ConfigureAwait(false);
            return false;
        }
    }
}
