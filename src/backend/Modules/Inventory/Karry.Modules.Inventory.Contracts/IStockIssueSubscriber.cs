using System.Data.Common;

namespace Karry.Modules.Inventory.Contracts;

/// <summary>A part that left a store, as other modules see it: which item, how many, in its base unit.</summary>
public sealed record IssuedPartLine(string ItemCode, decimal Quantity, string Unit);

/// <summary>
/// Parts issued from a store to a work order or a machine (US-P5-INV-05): what they cost out of the store, in the
/// currency of the store.
/// </summary>
public sealed record StockIssueSummary(Guid IssueId, Guid StoreId, Guid? WorkOrderId, Guid AssetId, string Currency, decimal Total, DateTimeOffset IssuedAt)
{
    public IReadOnlyList<IssuedPartLine> Lines { get; init; } = [];
}

/// <summary>
/// Told when parts are issued, in the Inventory outbox dispatcher's transaction and tenant (Maintenance puts the cost on
/// the work order). Delivery is at least once: a subscriber is idempotent.
/// </summary>
public interface IStockIssueSubscriber
{
    Task HandleAsync(StockIssueSummary issue, DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken);
}
