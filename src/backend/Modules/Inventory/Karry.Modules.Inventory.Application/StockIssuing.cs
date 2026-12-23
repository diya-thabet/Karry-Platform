using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.Inventory.Domain;
using Karry.Modules.Maintenance.Contracts;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>What is asked when parts leave a store: for a work order, or for a machine with a reason.</summary>
public sealed record StockIssueRequest
{
    public Guid? WorkOrderId { get; init; }

    public Guid? AssetId { get; init; }

    public string? Reason { get; init; }

    public IReadOnlyList<IssueLineInput>? Lines { get; init; }
}

/// <summary>An issue with the site of its store.</summary>
public sealed record StoreIssue(StockIssue Issue, Guid SiteId);

/// <summary>What an issue needs of the receiving side: the store's currency and its bins.</summary>
public sealed record IssuePosting(ReceiptPoster Poster, BinPosting Binning, BatchTaking Batches);

/// <summary>Where an issue may go: the work orders and machines of the company (other modules' answers).</summary>
public sealed record IssueTargets(IWorkOrderDirectory WorkOrders, IAssetDirectory Assets);

/// <summary>US-P5-INV-05: parts issued from a store to a work order or a machine, costed at the store's average (ADR-0058).</summary>
public sealed class StockIssuing(IStockStore stock, IStockItemStore items, IssuePosting posting, IssueTargets targets, StockAccess access, TimeProvider clock)
{
    public const int MaxLines = 100;

    public static readonly Error LinesInvalid = Error.Validation("inventory.issue_lines_invalid", "An issue has 1 to 100 lines.");

    public async Task<Result<StoreIssue>> IssueAsync(WarehouseId warehouse, StockIssueRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var store = await access.IssuingAsync(warehouse, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store.Error;
        }

        if (request.Lines is not { Count: > 0 and <= MaxLines } lines)
        {
            return LinesInvalid;
        }

        var target = await TargetAsync(request, cancellationToken).ConfigureAwait(false);
        return target.IsSuccess
            ? await stock.PostingAsync(() => PostAsync(store.Value, (target.Value, lines), cancellationToken), cancellationToken).ConfigureAwait(false)
            : target.Error;
    }

    public async Task<Result<IReadOnlyList<StoreIssue>>> IssuesAsync(WarehouseId warehouse, CancellationToken cancellationToken)
    {
        var store = await access.ReadingAsync(warehouse, cancellationToken).ConfigureAwait(false);
        if (!store.IsSuccess)
        {
            return store.Error;
        }

        var issues = await stock.IssuesAsync(warehouse, cancellationToken).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<StoreIssue>>([.. issues.Select(issue => new StoreIssue(issue, store.Value.SiteId))]);
    }

    /// <summary>A work order that takes parts (the machine is its own), or a machine in service with a reason.</summary>
    private async Task<Result<IssueTarget>> TargetAsync(StockIssueRequest request, CancellationToken cancellationToken)
    {
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        if (reason is { Length: > IssueTarget.ReasonMaxLength } || (request.WorkOrderId is null) == (request.AssetId is null))
        {
            return IssueTarget.Invalid;
        }

        if (request.WorkOrderId is { } orderId)
        {
            var order = await targets.WorkOrders.FindAsync(orderId, cancellationToken).ConfigureAwait(false);
            return order is { OpenForParts: true } ? new IssueTarget(orderId, order.AssetId, reason) : IssueTarget.WorkOrderUnusable;
        }

        if (reason is null)
        {
            return IssueTarget.Invalid;
        }

        var machine = await targets.Assets.FindAsync(request.AssetId!.Value, cancellationToken).ConfigureAwait(false);
        return machine is { Disposed: false } ? new IssueTarget(null, machine.AssetId, reason) : IssueTarget.AssetUnusable;
    }

    private async Task<Result<StoreIssue>> PostAsync(Warehouse store, (IssueTarget Target, IReadOnlyList<IssueLineInput> Lines) what, CancellationToken cancellationToken)
    {
        if (IssueRules.NamesAPieceTwice(what.Lines))
        {
            return IssueRules.BatchInvalid;
        }

        var placed = await posting.Binning.CheckAsync(store.Id, what.Lines.Select(line => line.BinId), cancellationToken).ConfigureAwait(false);
        if (!placed.IsSuccess)
        {
            return placed.Error;
        }

        var currency = await posting.Poster.CurrencyOfAsync(store, cancellationToken).ConfigureAwait(false);
        var taken = await TakeAsync(store, what.Lines, currency, cancellationToken).ConfigureAwait(false);
        if (!taken.IsSuccess)
        {
            return taken.Error;
        }

        var issue = StockIssue.Post(clock, store, new IssueContent(what.Target, currency, taken.Value), access.Subject);
        foreach (var line in issue.Lines)
        {
            foreach (var entry in StockEntry.Issued(clock, issue, line))
            {
                stock.Add(entry);
            }
        }

        stock.Add(issue);
        return await stock.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? new StoreIssue(issue, store.SiteId) : RecordVersions.Conflict;
    }

    /// <summary>Takes each line out of its balance and bin, and says what it cost; a line asks for more than is held, and nothing is kept.</summary>
    private async Task<Result<IReadOnlyList<IssueLine>>> TakeAsync(Warehouse store, IReadOnlyList<IssueLineInput> inputs, string currency, CancellationToken cancellationToken)
    {
        var balances = (await stock.BalancesAsync(store.Id, cancellationToken).ConfigureAwait(false)).ToDictionary(balance => balance.ItemId);
        var placements = (await stock.PlacementsAsync(store.Id, cancellationToken).ConfigureAwait(false)).ToDictionary(p => (p.ItemId, p.BinId, p.Lot));
        var lines = new List<IssueLine>(inputs.Count);
        foreach (var input in inputs)
        {
            var line = await TakeOneAsync(store, input, (balances, placements), currency, cancellationToken).ConfigureAwait(false);
            if (!line.IsSuccess)
            {
                return line.Error;
            }

            lines.Add(line.Value);
        }

        return lines;
    }

    private async Task<Result<IssueLine>> TakeOneAsync(
        Warehouse store, IssueLineInput input, (Dictionary<StockItemId, StockBalance> Balances, Dictionary<(StockItemId, BinId, string), StockPlacement> Placements) held, string currency, CancellationToken cancellationToken)
    {
        if (await items.FindAsync(new StockItemId(input.ItemId), cancellationToken).ConfigureAwait(false) is not { IsArchived: false } item)
        {
            return StockRules.ItemUnusable;
        }

        var batch = IssueRules.BatchOf(item.Sheet, input);
        if (!batch.IsSuccess)
        {
            return batch.Error;
        }

        var quantity = StockRules.BaseQuantity(item, input.Quantity, input.Pack);
        if (!quantity.IsSuccess)
        {
            return quantity.Error;
        }

        if (!held.Balances.TryGetValue(item.Id, out var balance) || balance.Quantity < quantity.Value)
        {
            return StockBalance.NotEnough;
        }

        if (balance.Currency != currency)
        {
            return StockBalance.CurrencyChanged;
        }

        var left = await posting.Batches.TakeAsync(store, (item.Id, batch.Value, input.BinId), quantity.Value, cancellationToken).ConfigureAwait(false);
        if (!left.IsSuccess)
        {
            return left.Error;
        }

        if (input.BinId is { } bin)
        {
            var taken = held.Placements.TryGetValue((item.Id, new BinId(bin), batch.Value.Lot ?? string.Empty), out var placement) ? placement.Take(quantity.Value) : StockPlacement.NotEnough;
            if (!taken.IsSuccess)
            {
                return taken.Error;
            }
        }

        var value = balance.Issue(quantity.Value);
        return value.IsSuccess
            ? new IssueLine { ItemId = item.Id.Value, ItemCode = item.Code, Entered = input, Quantity = quantity.Value, Unit = item.Sheet.Unit, Value = value.Value, BinId = input.BinId, Lot = batch.Value.Lot, Serials = batch.Value.Serials }
            : value.Error;
    }
}
