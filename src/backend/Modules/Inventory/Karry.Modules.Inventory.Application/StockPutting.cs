using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>
/// Puts posted lines into a store: the balances, the lots and serial numbers, and the bins (ADR-0057). The document, its
/// ledger entries, saving and the posting lock are the caller's.
/// </summary>
public sealed class StockPutting(IStockStore stock, ITransferStore transfers, BinPosting binning, TimeProvider clock)
{
    /// <inheritdoc cref="BinPosting.CheckAsync"/>
    public Task<Result<bool>> CheckBinsAsync(WarehouseId store, IEnumerable<Guid?> bins, CancellationToken cancellationToken) => binning.CheckAsync(store, bins, cancellationToken);

    public async Task<Result<bool>> PutAsync(Warehouse store, IReadOnlyList<IStockLine> lines, string currency, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(lines);
        var added = await AddToBalancesAsync(store, lines, currency, cancellationToken).ConfigureAwait(false);
        if (!added.IsSuccess)
        {
            return added;
        }

        var kept = await new BatchPosting(stock, transfers, clock).AddAsync(store, lines, cancellationToken).ConfigureAwait(false);
        if (kept.IsSuccess)
        {
            await binning.AddAsync(store, lines, cancellationToken).ConfigureAwait(false);
        }

        return kept;
    }

    private async Task<Result<bool>> AddToBalancesAsync(Warehouse store, IReadOnlyList<IStockLine> lines, string currency, CancellationToken cancellationToken)
    {
        var balances = (await stock.BalancesAsync(store.Id, cancellationToken).ConfigureAwait(false)).ToDictionary(b => b.ItemId);
        foreach (var line in lines)
        {
            var place = new StockPlace(store.Id, new StockItemId(line.ItemId));
            var amount = new StockAmount { Quantity = line.Quantity, Unit = line.Unit, Value = line.Value, Currency = currency };
            if (!balances.TryGetValue(place.ItemId, out var balance))
            {
                balance = StockBalance.Empty(clock, store, place, amount);
                balances.Add(place.ItemId, balance);
                stock.Add(balance);
            }

            var received = balance.Receive(amount);
            if (!received.IsSuccess)
            {
                return received.Error;
            }
        }

        return true;
    }
}
