using System.Globalization;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Inventory.Infrastructure;

/// <summary>A place in a store, as the store tablet keeps it.</summary>
public sealed record BinSyncRow(Guid Id, string Code, string? Name);

/// <summary>A store of the tablet's site that issues parts, with its bins (<c>@karry/offline</c> <c>StoreRow</c>).</summary>
public sealed record StoreSyncRow(Guid Id, string Name, string Kind, IReadOnlyList<BinSyncRow> Bins);

/// <summary>A pack of an item and how many base units it holds, as decimal text.</summary>
public sealed record PackSyncRow(string Name, string Quantity);

/// <summary>An item in use (<c>@karry/offline</c> <c>StockItemRow</c>); <see cref="Tracking"/> is <c>none</c>, <c>lot</c> or <c>serial</c>.</summary>
public sealed record StockItemSyncRow(Guid Id, string Code, string Name, string Unit)
{
    public required string Tracking { get; init; }

    public required IReadOnlyList<PackSyncRow> Packs { get; init; }
}

/// <summary>How much of a lot is held.</summary>
public sealed record LotSyncRow(string Lot, string Quantity);

/// <summary>A piece in stock and its bin.</summary>
public sealed record SerialSyncRow(string Serial, Guid? BinId);

/// <summary>What a bin holds of an item, of one lot when it has lots.</summary>
public sealed record PlacedSyncRow(Guid BinId, string? Lot, string Quantity);

/// <summary>What a store holds of an item (<c>@karry/offline</c> <c>StockRow</c>); quantities are decimal text. Never a cost or a value (sensitive).</summary>
public sealed record StockSyncRow(Guid Id, Guid WarehouseId, Guid ItemId, string Quantity)
{
    public required IReadOnlyList<LotSyncRow> Lots { get; init; }

    public required IReadOnlyList<SerialSyncRow> Serials { get; init; }

    public required IReadOnlyList<PlacedSyncRow> Placed { get; init; }
}

/// <summary>
/// What a store tablet downloads of the stock (ADR-0059 §9): the active stores of its site that issue, whole at every
/// pull; the items in use; and what those stores hold, of which a delta has what moved since, read from the ledger. The
/// stock of an archived store comes too, so that a restored store is not shown empty. Other tablets get none.
/// </summary>
internal sealed class StoreTabletSync(InventoryDbContext db) : ISyncSource
{
    public async Task<IReadOnlyList<SyncDelta>> ChangesAsync(SyncScope scope, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Role != DeviceRoles.Store)
        {
            return [];
        }

        var stores = await db.Warehouses.AsNoTracking()
            .Where(store => store.SiteId == scope.SiteId && store.Kind != WarehouseKind.Quarantine)
            .OrderBy(store => store.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            await StoresAsync([.. stores.Where(store => store.Status == WarehouseStatus.Active)], cancellationToken).ConfigureAwait(false),
            await ItemsAsync(since, cancellationToken).ConfigureAwait(false),
            await StockAsync([.. stores.Select(store => store.Id)], since, cancellationToken).ConfigureAwait(false),
        ];
    }

    private async Task<SyncDelta> StoresAsync(IReadOnlyList<Warehouse> stores, CancellationToken cancellationToken)
    {
        WarehouseId[] ids = [.. stores.Select(store => store.Id)];
        var bins = (await db.Bins.AsNoTracking()
            .Where(bin => ids.Contains(bin.WarehouseId) && bin.Status == BinStatus.Active)
            .OrderBy(bin => bin.Code)
            .ToListAsync(cancellationToken).ConfigureAwait(false)).ToLookup(bin => bin.WarehouseId);
        var rows = stores.Select(store => new StoreSyncRow(
            store.Id.Value, store.Sheet.Name, store.Kind.ToString().ToLowerInvariant(), [.. bins[store.Id].Select(bin => new BinSyncRow(bin.Id.Value, bin.Code, bin.Name))]));
        return new SyncDelta("stores", [.. rows], [], Replace: true);
    }

    private async Task<SyncDelta> ItemsAsync(DateTimeOffset? since, CancellationToken cancellationToken)
    {
        var items = await db.Items.AsNoTracking()
            .Where(item => since == null || item.ChangedAt >= since)
            .OrderBy(item => item.Code)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var rows = items.Where(item => !item.IsArchived).Select(item => new StockItemSyncRow(item.Id.Value, item.Code, item.Sheet.Name, item.Sheet.Unit)
        {
            Tracking = item.Sheet.Tracking,
            Packs = [.. item.Sheet.Packs.Select(pack => new PackSyncRow(pack.Name, Text(pack.Quantity)))],
        });
        return new SyncDelta("stockItems", [.. rows], since is null ? [] : [.. items.Where(item => item.IsArchived).Select(item => item.Id.Value)]);
    }

    private async Task<SyncDelta> StockAsync(WarehouseId[] stores, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        // Every movement leaves an entry, but for one between bins: what has neither since then has not changed.
        var rebinned = await RebinnedAsync(stores, since, cancellationToken).ConfigureAwait(false);
        var balances = await db.Balances.AsNoTracking()
            .Where(balance => stores.Contains(balance.WarehouseId))
            .Where(balance => since == null || rebinned.Contains(balance.ItemId) || db.Entries.Any(entry => entry.WarehouseId == balance.WarehouseId && entry.ItemId == balance.ItemId && entry.PostedAt >= since))
            .OrderBy(balance => balance.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var held = balances.Where(balance => balance.Quantity > 0).ToList();
        var where = await WhereAsync(stores, [.. held.Select(balance => balance.ItemId).Distinct()], cancellationToken).ConfigureAwait(false);
        return new SyncDelta("stock", [.. held.Select(where.Row)], since is null ? [] : [.. balances.Where(balance => balance.Quantity == 0).Select(balance => balance.Id)]);
    }

    /// <summary>The items put in another bin since then; a delta sends them again, of every store of the site.</summary>
    private async Task<StockItemId[]> RebinnedAsync(WarehouseId[] stores, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        if (since is null)
        {
            return [];
        }

        var moves = await db.BinMoves.AsNoTracking()
            .Where(move => stores.Contains(move.WarehouseId) && move.MovedAt >= since)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. moves.SelectMany(move => move.Lines).Select(line => new StockItemId(line.ItemId)).Distinct()];
    }

    private async Task<Whereabouts> WhereAsync(WarehouseId[] stores, StockItemId[] items, CancellationToken cancellationToken)
    {
        var lots = await db.Lots.AsNoTracking()
            .Where(lot => stores.Contains(lot.WarehouseId) && items.Contains(lot.ItemId) && lot.Quantity > 0).OrderBy(lot => lot.Lot)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var serials = await db.Serials.AsNoTracking()
            .Where(piece => stores.Contains(piece.WarehouseId) && items.Contains(piece.ItemId)).OrderBy(piece => piece.Serial)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var placed = await db.Placements.AsNoTracking()
            .Where(place => stores.Contains(place.WarehouseId) && items.Contains(place.ItemId) && place.Quantity > 0).OrderBy(place => place.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new Whereabouts(
            lots.ToLookup(lot => (lot.WarehouseId, lot.ItemId)), serials.ToLookup(piece => (piece.WarehouseId, piece.ItemId)), placed.ToLookup(place => (place.WarehouseId, place.ItemId)));
    }

    private static string Text(decimal quantity) => quantity.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>The lots, pieces and bins of the stock being sent, by store and item.</summary>
    private sealed record Whereabouts(
        ILookup<(WarehouseId, StockItemId), StockLot> Lots, ILookup<(WarehouseId, StockItemId), StockSerial> Serials, ILookup<(WarehouseId, StockItemId), StockPlacement> Placed)
    {
        public StockSyncRow Row(StockBalance balance)
        {
            var key = (balance.WarehouseId, balance.ItemId);
            return new StockSyncRow(balance.Id, balance.WarehouseId.Value, balance.ItemId.Value, Text(balance.Quantity))
            {
                Lots = [.. Lots[key].Select(lot => new LotSyncRow(lot.Lot, Text(lot.Quantity)))],
                Serials = [.. Serials[key].Select(piece => new SerialSyncRow(piece.Serial, piece.BinId))],
                Placed = [.. Placed[key].Select(place => new PlacedSyncRow(place.BinId.Value, place.Lot.Length == 0 ? null : place.Lot, Text(place.Quantity)))],
            };
        }
    }
}
