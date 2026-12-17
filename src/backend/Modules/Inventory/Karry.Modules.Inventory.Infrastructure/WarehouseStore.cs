using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Karry.Modules.Inventory.Infrastructure;

internal sealed class WarehouseStore(InventoryDbContext db) : IWarehouseStore
{
    public Task<Warehouse?> FindAsync(WarehouseId id, CancellationToken cancellationToken) =>
        db.Warehouses.SingleOrDefaultAsync(w => w.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Warehouse>> ListAsync(bool includeArchived, CancellationToken cancellationToken) =>
        await db.Warehouses.AsNoTracking().Where(w => includeArchived || w.Status == WarehouseStatus.Active)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<bool> TrySaveAsync(Warehouse store, CancellationToken cancellationToken)
    {
        if (db.Entry(store).State == EntityState.Detached)
        {
            db.Warehouses.Add(store);
        }

        // One SaveChanges is one transaction: the store, its outbox rows and ledger entries.
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}
