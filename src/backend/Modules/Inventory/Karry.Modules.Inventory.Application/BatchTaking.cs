using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>Takes the lots and serial numbers of an issue out of the store (ADR-0058 §5), in the posting's transaction.</summary>
public sealed class BatchTaking(IStockStore stock)
{
    public async Task<Result<bool>> TakeAsync(Warehouse store, (StockItemId Item, IssueBatch Batch, Guid? Bin) what, decimal quantity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(what.Batch);
        if (what.Batch.Lot is { } number)
        {
            var lot = (await stock.LotsAsync(store.Id, cancellationToken).ConfigureAwait(false)).SingleOrDefault(l => l.ItemId == what.Item && l.Lot == number);
            return lot is null ? StockLot.NotEnough : lot.Take(quantity);
        }

        return what.Batch.Serials.Count == 0 ? true : await TakeSerialsAsync(store, what, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<bool>> TakeSerialsAsync(Warehouse store, (StockItemId Item, IssueBatch Batch, Guid? Bin) what, CancellationToken cancellationToken)
    {
        var held = (await stock.SerialsInAsync(store.Id, what.Batch.Serials, cancellationToken).ConfigureAwait(false)).Where(s => s.ItemId == what.Item && s.BinId == what.Bin).ToList();
        if (held.Count != what.Batch.Serials.Count)
        {
            return IssueRules.SerialMissing;
        }

        foreach (var serial in held)
        {
            stock.Remove(serial);
        }

        return true;
    }
}
