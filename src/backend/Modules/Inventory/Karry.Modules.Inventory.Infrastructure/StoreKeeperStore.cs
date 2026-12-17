using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Inventory.Infrastructure;

internal sealed class StoreKeeperStore(InventoryDbContext db) : IStoreKeeperStore
{
    public async Task<IReadOnlyList<StoreKeeper>> ListAsync(WarehouseId warehouse, CancellationToken cancellationToken) =>
        await db.Keepers.Where(k => k.WarehouseId == warehouse).ToListAsync(cancellationToken).ConfigureAwait(false);

    public void Add(StoreKeeper keeper) => db.Keepers.Add(keeper);

    public Task<bool> TrySaveAsync(CancellationToken cancellationToken) => db.TrySaveAsync(cancellationToken);
}
