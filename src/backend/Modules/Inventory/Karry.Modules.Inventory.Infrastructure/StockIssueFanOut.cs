using Karry.BuildingBlocks.Outbox;
using Karry.Modules.Inventory.Contracts;
using Karry.Modules.Inventory.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Karry.Modules.Inventory.Infrastructure;

/// <summary>
/// Publishes <see cref="StockIssued"/> to other modules through <see cref="IStockIssueSubscriber"/>, in the dispatcher's
/// transaction (they may not reference this module's domain events). A failing subscriber fails the message, which the
/// dispatcher retries for every subscriber: they are idempotent by contract.
/// </summary>
internal sealed class StockIssueFanOut(IEnumerable<IStockIssueSubscriber> subscribers) : IDomainEventSubscriber<StockIssued>
{
    public async Task HandleAsync(StockIssued domainEvent, DomainEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        ArgumentNullException.ThrowIfNull(context);
        var content = domainEvent.Content;
        var summary = new StockIssueSummary(domainEvent.IssueId, domainEvent.WarehouseId, content.Target.WorkOrderId, content.Target.AssetId)
        {
            Currency = content.Currency,
            Total = content.Lines.Sum(line => line.Value),
            IssuedAt = domainEvent.OccurredAt,
            Lines = [.. content.Lines.Select(line => new IssuedPartLine(line.ItemCode, line.Quantity, line.Unit) { Serials = line.Serials })],
        };
        var connection = context.Db.Database.GetDbConnection();
        var transaction = context.Db.Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException("Stock issues are handed on in the dispatcher's transaction.");
        foreach (var subscriber in subscribers)
        {
            await subscriber.HandleAsync(summary, connection, transaction, cancellationToken).ConfigureAwait(false);
        }
    }
}
