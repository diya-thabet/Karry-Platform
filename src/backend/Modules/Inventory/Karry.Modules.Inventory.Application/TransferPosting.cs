using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>The stock a transfer leaves and enters.</summary>
public sealed record TransferStock(IStockStore Stock, StockTaking Taking, StockPutting Putting, TimeProvider Clock);

/// <summary>
/// The books of a transfer: whatever leaves or enters a store gets on the road or off it in the same transaction, under
/// the company's posting lock (ADR-0060 §1).
/// </summary>
public sealed class TransferPosting(TransferStock moved, ITransferStore transfers, TransferView view, TransferParties parties)
{
    public TimeProvider Clock => moved.Clock;

    /// <summary>One step of a transfer the caller sees: read, taken and saved together, or not at all.</summary>
    public Task<Result<StoreTransfer>> StepAsync(StockTransferId id, Func<StockTransfer, TransferRoute, Task<Result<bool>>> step, CancellationToken cancellationToken) =>
        moved.Stock.PostingAsync(
            async () =>
            {
                var found = await view.FindAsync(id, cancellationToken).ConfigureAwait(false);
                if (!found.IsSuccess)
                {
                    return found.Error;
                }

                var (transfer, route) = found.Value;
                var done = await step(transfer, route).ConfigureAwait(false);
                if (!done.IsSuccess)
                {
                    return done.Error;
                }

                return await moved.Stock.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? Result.Success(view.Of(transfer, route)) : RecordVersions.Conflict;
            },
            cancellationToken);

    /// <summary>
    /// What the lines take out of the sender's stock, and what it is worth there: the quantity counted when the transfer was
    /// prepared, whatever a pack holds today. The lines keep what was typed.
    /// </summary>
    public async Task<Result<IReadOnlyList<IssueLine>>> TakeAsync(StockTransfer transfer, Warehouse from, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        var counted = transfer.Lines.Select(line => line.Entered with { Quantity = line.Quantity, Pack = null });
        var taken = await moved.Taking.TakeAsync(from, [.. counted], (transfer.Currency, ArchivedToo: false), cancellationToken).ConfigureAwait(false);
        return taken.IsSuccess
            ? Result.Success<IReadOnlyList<IssueLine>>([.. taken.Value.Zip(transfer.Lines, (line, prepared) => line with { Entered = prepared.Entered })])
            : taken.Error;
    }

    /// <summary>The goods are out of the sender's stock and on the road.</summary>
    public void Leave(StockTransfer transfer)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        Post(transfer, [.. transfer.Lines.Select((line, at) => new PlacedLine(at, line))], (transfer.FromId, transfer.DispatchedAt!.Value, -1));
    }

    /// <summary>The goods are off the road and in the stock of a store, at the value they have on the road.</summary>
    public async Task<Result<bool>> EnterAsync(StockTransfer transfer, (Warehouse Store, DateTimeOffset At) where, IReadOnlyList<PlacedLine> goods, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        var store = where.Store;
        var placed = await moved.Putting.CheckBinsAsync(store.Id, goods.Select(one => one.Line.BinId), cancellationToken).ConfigureAwait(false);
        if (!placed.IsSuccess)
        {
            return placed.Error;
        }

        // Off the road before it is put away: a piece is never in two places, and the store asks whether it is.
        Post(transfer, goods, (store.Id, where.At, 1));
        return await parties.ValuedInAsync(store, transfer.Currency, cancellationToken).ConfigureAwait(false)
            ? await moved.Putting.PutAsync(store, [.. goods.Select(one => one.Line)], transfer.Currency, cancellationToken).ConfigureAwait(false)
            : StockBalance.CurrencyChanged;
    }

    /// <summary>The goods are off the road and in no stock: written off.</summary>
    public void Lose(StockTransfer transfer, PlacedLine goods, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        OffOrOn(transfer, goods, StockEntry.Transferred(moved.Clock, transfer, goods.Line, (transfer.ToId, at, 1)));
    }

    /// <summary>The ledger of the store the goods left or entered, and the same on the road the other way round.</summary>
    private void Post(StockTransfer transfer, IReadOnlyList<PlacedLine> goods, (WarehouseId Store, DateTimeOffset At, int Sign) how)
    {
        foreach (var one in goods)
        {
            var entries = StockEntry.Transferred(moved.Clock, transfer, one.Line, how).ToList();
            entries.ForEach(moved.Stock.Add);
            OffOrOn(transfer, one, entries);
        }
    }

    private void OffOrOn(StockTransfer transfer, PlacedLine goods, IEnumerable<StockEntry> entries)
    {
        foreach (var entry in entries)
        {
            transfers.Add(TransitEntry.Against(moved.Clock, transfer, goods.At, entry));
        }
    }
}
