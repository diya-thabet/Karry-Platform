using Karry.Modules.Maintenance.Contracts;

namespace Karry.Modules.Inventory.Application;

/// <summary>What an issue cost out of the store, or a return below zero, with its store.</summary>
public sealed record PostedCost(Guid Id, Guid WarehouseId, decimal Total);

/// <summary>
/// Whether Maintenance was told what each issue and return cost (ADR-0058): the cost goes there by an event, so one that
/// was never delivered leaves a work order that costs too little or too much.
/// </summary>
public sealed class IssuedCostCheck(IStockAudit audit, IIssuedPartCosts costs)
{
    /// <summary>What was posted later may still be on its way.</summary>
    public static readonly TimeSpan OnItsWay = TimeSpan.FromHours(1);

    /// <summary>How far back a night looks: one that is missing is found on the first night, and on each one after.</summary>
    public static readonly TimeSpan LooksBack = TimeSpan.FromDays(35);

    public async Task<IReadOnlyList<StockDifference>> DifferencesAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var posted = await audit.PostedCostsAsync(now - LooksBack, now - OnItsWay, cancellationToken).ConfigureAwait(false);
        if (posted.Count == 0)
        {
            return [];
        }

        var told = await costs.OfIssuesAsync([.. posted.Select(cost => cost.Id)], cancellationToken).ConfigureAwait(false);
        return [.. posted
            .Where(cost => !told.TryGetValue(cost.Id, out var amount) || amount != cost.Total)
            .Select(cost => new StockDifference("cost", cost.WarehouseId, cost.Id, cost.Total, told.GetValueOrDefault(cost.Id)))];
    }
}
