using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>Keeps the lots and serial numbers that came into a store (ADR-0057 §11), in the posting's transaction.</summary>
public sealed class BatchPosting(IStockStore stock, ITransferStore transfers, TimeProvider clock)
{
    public static readonly Error SerialHeld = Error.Conflict("inventory.receipt_serial_held", "A serial number of this receipt is already in stock, or on its way between two stores.");

    public async Task<Result<bool>> AddAsync(Warehouse store, IReadOnlyList<IStockLine> lines, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var lots = (await stock.LotsAsync(store.Id, cancellationToken).ConfigureAwait(false)).ToDictionary(lot => (lot.ItemId, lot.Lot));
        var seen = new HashSet<(StockItemId, string)>();
        foreach (var line in lines)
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

    private async Task<bool> HeldAsync(StockItemId item, IReadOnlyList<string> serials, CancellationToken cancellationToken)
    {
        if (serials.Count == 0)
        {
            return false;
        }

        var held = (await stock.SerialsAsync(item, cancellationToken).ConfigureAwait(false)).Select(piece => piece.Serial);
        var onRoad = (await transfers.OnRoadAsync(item, cancellationToken).ConfigureAwait(false)).Select(piece => piece.Serial);
        return held.Concat(onRoad).Intersect(serials, StringComparer.Ordinal).Any();
    }
}
