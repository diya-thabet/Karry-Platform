using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>A piece in stock, with the store that has it and that store's site.</summary>
public sealed record FoundSerial(string Serial, Guid WarehouseId, Guid SiteId);

/// <summary>Where a piece followed by serial number is (US-P5-INV-08), among the stores the caller sees.</summary>
public sealed class SerialFinder(IStockStore stock, IStockItemStore items, IWarehouseStore stores, StockAccess access)
{
    public async Task<Result<IReadOnlyList<FoundSerial>>> FindAsync(StockItemId item, string? number, CancellationToken cancellationToken)
    {
        if (await items.FindAsync(item, cancellationToken).ConfigureAwait(false) is null)
        {
            return ItemCatalog.NotFound;
        }

        var sites = (await stores.ListAsync(includeArchived: true, cancellationToken).ConfigureAwait(false))
            .Where(access.Reads).ToDictionary(store => store.Id, store => store.SiteId);
        var wanted = Batch.Tidy(number);
        var held = await stock.SerialsAsync(item, cancellationToken).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<FoundSerial>>(
            [.. held.Where(piece => sites.ContainsKey(piece.WarehouseId) && (wanted.Length == 0 || piece.Serial == wanted))
                .OrderBy(piece => piece.Serial, StringComparer.Ordinal)
                .Select(piece => new FoundSerial(piece.Serial, piece.WarehouseId.Value, sites[piece.WarehouseId]))]);
    }
}
