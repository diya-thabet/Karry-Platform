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

    public async Task<IReadOnlyList<StockItem>> FindByCodesAsync(IReadOnlyCollection<string> codes, CancellationToken cancellationToken) =>
        await db.Items.Where(i => codes.Contains(i.Code)).ToListAsync(cancellationToken).ConfigureAwait(false);

    public void Add(StockItem item) => db.Items.Add(item);

    public Task<bool> TrySaveAllAsync(CancellationToken cancellationToken) => db.TrySaveAsync(cancellationToken);

    public Task<bool> TrySaveAsync(StockItem item, CancellationToken cancellationToken)
    {
        if (db.Entry(item).State == EntityState.Detached)
        {
            db.Items.Add(item);
        }

        return db.TrySaveAsync(cancellationToken);
    }
}
