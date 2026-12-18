using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>Keeps the lots and serial numbers of a posted receipt (ADR-0057 §11), in the posting's transaction.</summary>
public sealed class BatchPosting(IStockStore stock, TimeProvider clock)
{
    public static readonly Error SerialHeld = Error.Conflict("inventory.receipt_serial_held", "A serial number of this receipt is already in stock.");

    public async Task<Result<bool>> AddAsync(Warehouse store, GoodsReceipt receipt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(receipt);
        var lots = (await stock.LotsAsync(store.Id, cancellationToken).ConfigureAwait(false)).ToDictionary(lot => (lot.ItemId, lot.Lot));
        var seen = new HashSet<(StockItemId, string)>();
        foreach (var line in receipt.Lines)
        {
            var place = new StockPlace(store.Id, new StockItemId(line.ItemId));
            if (line.Lot is { } number)
            {
                AddToLot(store, place, (lots, number), line.Quantity);
            }

            var held = await HeldAsync(place.ItemId, line.Serials, cancellationToken).ConfigureAwait(false);
            if (held || !line.Serials.All(serial => seen.Add((place.ItemId, serial))))
            {
                return SerialHeld;
            }

            foreach (var serial in line.Serials)
            {
                stock.Add(StockSerial.In(clock, store, place, (serial, line.BinId)));
            }
        }

        return true;
    }

    private void AddToLot(Warehouse store, StockPlace place, (Dictionary<(StockItemId, string), StockLot> Known, string Number) lot, decimal quantity)
    {
        if (!lot.Known.TryGetValue((place.ItemId, lot.Number), out var held))
        {
            held = StockLot.Empty(clock, store, place, lot.Number);
            lot.Known.Add((place.ItemId, lot.Number), held);
            stock.Add(held);
        }

        held.Add(quantity);
    }

    private async Task<bool> HeldAsync(StockItemId item, IReadOnlyList<string> serials, CancellationToken cancellationToken) =>
        serials.Count > 0 && (await stock.SerialsAsync(item, cancellationToken).ConfigureAwait(false))
            .Any(held => serials.Contains(held.Serial, StringComparer.Ordinal));
}
