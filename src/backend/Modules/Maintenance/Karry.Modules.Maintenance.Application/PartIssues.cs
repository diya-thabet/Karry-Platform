using System.Data.Common;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Inventory.Contracts;
using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Application;

/// <summary>What parts issued to a work order cost in one currency.</summary>
public sealed record PartsIssued(string Currency, decimal Amount);

/// <summary>What a work order is shown with: whether the caller may see its costs, and what parts issued to it cost.</summary>
public sealed record WorkOrderView(WorkOrderAccess Access, IPartIssueStore Issued);

/// <summary>Persistence port of what issued parts cost.</summary>
public interface IPartIssueStore
{
    /// <summary>Works in the transaction of the caller (the Inventory outbox dispatcher).</summary>
    Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(Guid issueId, CancellationToken cancellationToken);

    Task AddAsync(PartIssue issue, CancellationToken cancellationToken);

    /// <summary>What went to each of these work orders, by currency, the one of the first issue first; one without issues is left out.</summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<PartsIssued>>> OfOrdersAsync(IReadOnlyCollection<Guid> workOrderIds, CancellationToken cancellationToken);
}

/// <summary>
/// Parts were issued in Inventory: their cost is kept for the work order, or the machine (US-P5-INV-05 AC3), in the
/// Inventory dispatcher's transaction. Idempotent: an issue already kept changes nothing.
/// </summary>
public sealed class PartIssueRecorder(IPartIssueStore store, ITenantContext tenant) : IStockIssueSubscriber
{
    public async Task HandleAsync(StockIssueSummary issue, DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(issue);
        await store.JoinAsync(new Joined(connection, transaction), cancellationToken).ConfigureAwait(false);
        if (await store.ExistsAsync(issue.IssueId, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var company = tenant.Current ?? throw new InvalidOperationException("Parts are issued in a company.");
        await store.AddAsync(PartIssue.Of(company, issue.IssueId, (issue.WorkOrderId, issue.AssetId), (issue.Currency, issue.Total, issue.IssuedAt)), cancellationToken).ConfigureAwait(false);
    }

    private sealed record Joined(DbConnection Connection, DbTransaction Transaction) : ISyncTransaction;
}
