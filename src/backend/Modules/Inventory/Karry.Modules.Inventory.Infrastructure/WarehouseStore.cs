using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Inventory.Infrastructure;

internal sealed class WarehouseStore(InventoryDbContext db) : IWarehouseStore
{
    public Task<Warehouse?> FindAsync(WarehouseId id, CancellationToken cancellationToken) =>
        db.Warehouses.SingleOrDefaultAsync(w => w.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Warehouse>> ListAsync(bool includeArchived, CancellationToken cancellationToken) =>
        await db.Warehouses.AsNoTracking().Where(w => includeArchived || w.Status == WarehouseStatus.Active)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<bool> HasOpenTransferAsync(WarehouseId id, CancellationToken cancellationToken) =>
        db.Transfers.AnyAsync(t => (t.FromId == id || t.ToId == id) && (t.Status == TransferStatus.Prepared || t.Status == TransferStatus.Dispatched), cancellationToken);

    public Task<bool> TrySaveAsync(Warehouse store, CancellationToken cancellationToken)
    {
        if (db.Entry(store).State == EntityState.Detached)
        {
            db.Warehouses.Add(store);
        }

        return db.TrySaveAsync(cancellationToken);
    }
}
