using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>Which bin lines go into or come out of: checked against the store's bins, and kept as placements (ADR-0057 §13).</summary>
public sealed class BinPosting(IStockStore stock, IBinStore bins, TimeProvider clock)
{
    /// <summary>A store with bins needs a bin on every line; a store without takes none; the bin is of the store and in use.</summary>
    public async Task<Result<bool>> CheckAsync(WarehouseId store, IEnumerable<Guid?> lineBins, CancellationToken cancellationToken)
    {
        var active = (await bins.ListAsync(store, cancellationToken).ConfigureAwait(false))
            .Where(bin => bin.Status == BinStatus.Active).Select(bin => bin.Id.Value).ToHashSet();
        foreach (var line in lineBins)
        {
            if (active.Count == 0 ? line is not null : line is null)
            {
                return line is null ? Bin.Required : Bin.Unknown;
            }

            if (line is { } bin && !active.Contains(bin))
            {
                return Bin.Unknown;
            }
        }

        return true;
    }

    /// <summary>What each item has in the store's bins, by bin code and lot.</summary>
    public async Task<Dictionary<StockItemId, IReadOnlyList<PlacedQuantity>>> PlacedAsync(WarehouseId store, CancellationToken cancellationToken)
    {
        var codes = (await bins.ListAsync(store, cancellationToken).ConfigureAwait(false)).ToDictionary(bin => bin.Id, bin => bin.Code);
        return (await stock.PlacementsAsync(store, cancellationToken).ConfigureAwait(false))
            .Where(placement => placement.Quantity > 0)
            .GroupBy(placement => placement.ItemId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<PlacedQuantity>)[.. group
                    .Select(placement => new PlacedQuantity(codes[placement.BinId], placement.Lot.Length == 0 ? null : placement.Lot, placement.Quantity))
                    .OrderBy(placed => placed.Bin, StringComparer.Ordinal)]);
    }

    public async Task AddAsync(Warehouse store, IReadOnlyList<IStockLine> lines, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var known = (await stock.PlacementsAsync(store.Id, cancellationToken).ConfigureAwait(false)).ToDictionary(p => (p.ItemId, p.BinId, p.Lot));
        foreach (var line in lines.Where(line => line.BinId is not null))
        {
            Put(store, known, line);
        }
    }

    /// <summary>Adds one line to its bin, among the <paramref name="known"/> placements of the store, which gains the bin's first of a kind.</summary>
    public void Put(Warehouse store, Dictionary<(StockItemId Item, BinId Bin, string Lot), StockPlacement> known, IStockLine line)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(line);
        var place = new StockPlace(store.Id, new StockItemId(line.ItemId));
        var key = (place.ItemId, new BinId(line.BinId!.Value), line.Lot ?? string.Empty);
        if (!known.TryGetValue(key, out var placement))
        {
            placement = StockPlacement.Empty(clock, store, place, (key.Item2, line.Lot));
            known.Add(key, placement);
            stock.Add(placement);
        }

        placement.Add(line.Quantity);
    }
}
