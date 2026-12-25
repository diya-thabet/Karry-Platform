using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>
/// Changes which bin stock of a store is in: the placements, and the bin of each serial number. Balances, lots and the
/// ledger stay as they are. The document, saving and the posting lock are the caller's.
/// </summary>
public sealed class BinShifting(IStockStore stock, IStockItemStore items, IBinStore bins, BinPosting binning)
{
    /// <summary>Shifts the lines one after the other, so that a line may take what an earlier one has put.</summary>
    public async Task<Result<IReadOnlyList<BinMoveLine>>> ShiftAsync(Warehouse store, IReadOnlyList<BinMoveLineInput> inputs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(inputs);
        var known = await binning.CheckAsync(store.Id, inputs.Select(line => line.ToBinId), cancellationToken).ConfigureAwait(false);
        if (!known.IsSuccess)
        {
            return known.Error;
        }

        if (inputs.Any(line => line.ToBinId is null))
        {
            // A store without bins: there is nowhere to move to.
            return Bin.Unknown;
        }

        var shelves = new Shelves(
            (await stock.PlacementsAsync(store.Id, cancellationToken).ConfigureAwait(false)).ToDictionary(p => (p.ItemId, p.BinId, p.Lot)),
            (await bins.ListAsync(store.Id, cancellationToken).ConfigureAwait(false)).ToDictionary(bin => bin.Id.Value, bin => bin.Code));
        var lines = new List<BinMoveLine>(inputs.Count);
        foreach (var input in inputs)
        {
            var line = await ShiftOneAsync(store, input, shelves, cancellationToken).ConfigureAwait(false);
            if (!line.IsSuccess)
            {
                return line.Error;
            }

            lines.Add(line.Value);
        }

        return lines;
    }

    private sealed record Shelves(Dictionary<(StockItemId Item, BinId Bin, string Lot), StockPlacement> Placed, Dictionary<Guid, string> Codes);

    private async Task<Result<BinMoveLine>> ShiftOneAsync(Warehouse store, BinMoveLineInput input, Shelves shelves, CancellationToken cancellationToken)
    {
        var counted = await CountAsync(input, shelves.Codes, cancellationToken).ConfigureAwait(false);
        if (!counted.IsSuccess)
        {
            return counted.Error;
        }

        var line = counted.Value;
        var taken = line.FromBinId is { } from
            ? TakeFromBin(line, new BinId(from), shelves)
            : await TakeUnplacedAsync(store.Id, line, shelves, cancellationToken).ConfigureAwait(false);
        if (!taken.IsSuccess)
        {
            return taken.Error;
        }

        var moved = await MovePiecesAsync(store.Id, line, cancellationToken).ConfigureAwait(false);
        if (!moved.IsSuccess)
        {
            return moved.Error;
        }

        binning.Put(store, shelves.Placed, line);
        return line;
    }

    /// <summary>The line checked against its item, no longer in use or not: what is left of one still lies somewhere.</summary>
    private async Task<Result<BinMoveLine>> CountAsync(BinMoveLineInput input, Dictionary<Guid, string> codes, CancellationToken cancellationToken)
    {
        if (await items.FindAsync(new StockItemId(input.ItemId), cancellationToken).ConfigureAwait(false) is not { } item)
        {
            return StockRules.ItemUnusable;
        }

        if (!StockRules.IsQuantity(input.Quantity))
        {
            return StockRules.QuantityInvalid;
        }

        var batch = IssueRules.BatchOf(item.Sheet, new IssueLineInput { ItemId = input.ItemId, Quantity = input.Quantity, Lot = input.Lot, Serials = input.Serials });
        if (!batch.IsSuccess)
        {
            return batch.Error;
        }

        if (input.FromBinId is { } from && !codes.ContainsKey(from))
        {
            return Bin.Unknown;
        }

        return new BinMoveLine
        {
            ItemId = input.ItemId,
            ItemCode = item.Code,
            Quantity = input.Quantity,
            Unit = item.Sheet.Unit,
            Lot = batch.Value.Lot,
            Serials = batch.Value.Serials,
            FromBinId = input.FromBinId,
            FromBin = input.FromBinId is { } bin ? codes[bin] : null,
            ToBinId = input.ToBinId!.Value,
            ToBin = codes[input.ToBinId.Value],
        };
    }

    private static Result<bool> TakeFromBin(BinMoveLine line, BinId from, Shelves shelves) =>
        shelves.Placed.TryGetValue((new StockItemId(line.ItemId), from, line.Lot ?? string.Empty), out var placement) ? placement.Take(line.Quantity) : StockPlacement.NotEnough;

    /// <summary>Stock without a bin is what the store holds (of the lot) less what its bins hold; putting it in one is what takes it.</summary>
    private async Task<Result<bool>> TakeUnplacedAsync(WarehouseId store, BinMoveLine line, Shelves shelves, CancellationToken cancellationToken)
    {
        var item = new StockItemId(line.ItemId);
        var held = line.Lot is { } lot
            ? (await stock.LotsAsync(store, cancellationToken).ConfigureAwait(false)).SingleOrDefault(one => one.ItemId == item && one.Lot == lot)?.Quantity
            : (await stock.BalancesAsync(store, cancellationToken).ConfigureAwait(false)).SingleOrDefault(one => one.ItemId == item)?.Quantity;
        var placed = shelves.Placed.Values.Where(one => one.ItemId == item && one.Lot == (line.Lot ?? string.Empty)).Sum(one => one.Quantity);
        return line.Quantity <= (held ?? 0) - placed ? true : BinMove.UnplacedShort;
    }

    private async Task<Result<bool>> MovePiecesAsync(WarehouseId store, BinMoveLine line, CancellationToken cancellationToken)
    {
        if (line.Serials.Count == 0)
        {
            return true;
        }

        var item = new StockItemId(line.ItemId);
        var pieces = (await stock.SerialsInAsync(store, line.Serials, cancellationToken).ConfigureAwait(false))
            .Where(piece => piece.ItemId == item && piece.BinId == line.FromBinId).ToList();
        foreach (var piece in pieces)
        {
            piece.PutIn(new BinId(line.ToBinId));
        }

        return pieces.Count == line.Serials.Count ? true : IssueRules.SerialMissing;
    }
}
