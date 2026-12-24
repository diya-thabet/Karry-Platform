using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>A piece in stock, with the store that has it and that store's site.</summary>
public sealed record FoundSerial(string Serial, Guid WarehouseId, Guid SiteId);

/// <summary>A piece that is in no store: it is on its way between two.</summary>
public sealed record SerialOnRoad(string Serial, Guid TransferId, string Number);

/// <summary>The pieces in a store, and those on the road.</summary>
public sealed record FoundSerials(IReadOnlyList<FoundSerial> InStore, IReadOnlyList<SerialOnRoad> OnRoad);

/// <summary>Where a piece followed by serial number is (US-P5-INV-08), among the stores the caller sees.</summary>
public sealed class SerialFinder(IStockStore stock, IStockItemStore items, IWarehouseStore stores, TransferView transfers, StockAccess access)
{
    public async Task<Result<FoundSerials>> FindAsync(StockItemId item, string? number, CancellationToken cancellationToken)
    {
        if (await items.FindAsync(item, cancellationToken).ConfigureAwait(false) is null)
        {
            return ItemCatalog.NotFound;
        }

        var sites = (await stores.ListAsync(includeArchived: true, cancellationToken).ConfigureAwait(false))
            .Where(access.Reads).ToDictionary(store => store.Id, store => store.SiteId);
        var wanted = Batch.Tidy(number);
        var held = await stock.SerialsAsync(item, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<FoundSerial> inStore = [.. held.Where(piece => sites.ContainsKey(piece.WarehouseId) && (wanted.Length == 0 || piece.Serial == wanted))
            .OrderBy(piece => piece.Serial, StringComparer.Ordinal)
            .Select(piece => new FoundSerial(piece.Serial, piece.WarehouseId.Value, sites[piece.WarehouseId]))];
        var onRoad = await transfers.OnRoadAsync(item, cancellationToken).ConfigureAwait(false);
        return new FoundSerials(inStore, [.. onRoad.Where(piece => wanted.Length == 0 || piece.Serial == wanted)]);
    }
}
