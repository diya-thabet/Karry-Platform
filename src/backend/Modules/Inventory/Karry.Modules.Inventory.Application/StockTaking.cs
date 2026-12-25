using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>
/// Takes lines out of a store: the balances, the lots and serial numbers, and the bins, at what they are worth
/// (ADR-0058 §1, §2). The document, its ledger entries, saving and the posting lock are the caller's.
/// </summary>
public sealed class StockTaking(IStockStore stock, IStockItemStore items, BinPosting binning, BatchTaking batches)
{
    /// <summary>Takes each line out, and says what it cost; when a line asks for more than is held, the caller keeps nothing.</summary>
    /// <param name="store">The store.</param>
    /// <param name="inputs">What is taken.</param>
    /// <param name="terms">The store's currency, and whether items no longer in use are taken too (stock of them can only be written off).</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    public async Task<Result<IReadOnlyList<IssueLine>>> TakeAsync(Warehouse store, IReadOnlyList<IssueLineInput> inputs, (string Currency, bool ArchivedToo) terms, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(inputs);
        if (IssueRules.NamesAPieceTwice(inputs))
        {
            return IssueRules.BatchInvalid;
        }

        var placed = await binning.CheckAsync(store.Id, inputs.Select(line => line.BinId), cancellationToken).ConfigureAwait(false);
        if (!placed.IsSuccess)
        {
            return placed.Error;
        }

        var balances = (await stock.BalancesAsync(store.Id, cancellationToken).ConfigureAwait(false)).ToDictionary(balance => balance.ItemId);
        var placements = (await stock.PlacementsAsync(store.Id, cancellationToken).ConfigureAwait(false)).ToDictionary(p => (p.ItemId, p.BinId, p.Lot));
        var lines = new List<IssueLine>(inputs.Count);
        foreach (var input in inputs)
        {
            var line = await TakeOneAsync(store, input, (balances, placements), terms, cancellationToken).ConfigureAwait(false);
            if (!line.IsSuccess)
            {
                return line.Error;
            }

            lines.Add(line.Value);
        }

        return lines;
    }

    private async Task<Result<IssueLine>> TakeOneAsync(
        Warehouse store, IssueLineInput input, (Dictionary<StockItemId, StockBalance> Balances, Dictionary<(StockItemId, BinId, string), StockPlacement> Placements) held, (string Currency, bool ArchivedToo) terms, CancellationToken cancellationToken)
    {
        if (await items.FindAsync(new StockItemId(input.ItemId), cancellationToken).ConfigureAwait(false) is not { } item || (item.IsArchived && !terms.ArchivedToo))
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

        if (!balance.TakesCurrency(terms.Currency))
        {
            return StockBalance.CurrencyChanged;
        }

        var left = await batches.TakeAsync(store, (item.Id, batch.Value, input.BinId), quantity.Value, cancellationToken).ConfigureAwait(false);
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
