using System.Data.Common;
using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Tenancy;

namespace Karry.BuildingBlocks.Ledger;

/// <summary>
/// A domain event to record in a tenant's audit ledger (US-P1-AUD-01), with what it is about for the audit viewer's
/// filters (ADR-0029 §1; kept beside the chain, never hashed).
/// </summary>
public sealed record LedgerRecord(TenantId Tenant, Guid EventId, string EventType, string Payload, DateTimeOffset OccurredAt, AuditSubject? Subject = null);

/// <summary>The caller's open transaction and the tenant of its unit of work (null for platform work, such as provisioning).</summary>
public sealed record LedgerTransaction(DbConnection Connection, DbTransaction Transaction, TenantId? UnitOfWorkTenant);

/// <summary>
/// Appends ledger entries <b>inside the caller's transaction</b> (ADR-0008): <see cref="Persistence.ModuleDbContext"/>
/// calls it after saving the business change and outbox rows, before committing, so all three commit or roll back
/// together. Implemented by the Trust module.
/// </summary>
public interface ILedgerWriter
{
    Task AppendAsync(LedgerTransaction transaction, IReadOnlyList<LedgerRecord> records, CancellationToken cancellationToken);
}
