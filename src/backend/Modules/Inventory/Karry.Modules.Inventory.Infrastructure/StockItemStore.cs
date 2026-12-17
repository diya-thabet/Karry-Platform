using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Inventory.Infrastructure;

internal sealed class StockItemStore(InventoryDbContext db) : IStockItemStore
{
    public Task<StockItem?> FindAsync(StockItemId id, CancellationToken cancellationToken) =>
        db.Items.SingleOrDefaultAsync(i => i.Id == id, cancellationToken);

    public async Task<IReadOnlyList<StockItem>> ListAsync(bool includeArchived, CancellationToken cancellationToken) =>
        await db.Items.AsNoTracking().Where(i => includeArchived || !i.IsArchived).ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<bool> TrySaveAsync(StockItem item, CancellationToken cancellationToken)
    {
        if (db.Entry(item).State == EntityState.Detached)
        {
            db.Items.Add(item);
        }

        return db.TrySaveAsync(cancellationToken);
    }
}
