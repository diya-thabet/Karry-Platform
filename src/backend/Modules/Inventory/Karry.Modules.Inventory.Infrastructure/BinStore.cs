using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Inventory.Infrastructure;

internal sealed class BinStore(InventoryDbContext db) : IBinStore
{
    public async Task<IReadOnlyList<Bin>> ListAsync(WarehouseId store, CancellationToken cancellationToken) =>
        await db.Bins.Where(b => b.WarehouseId == store).ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<Bin?> FindAsync(BinId id, CancellationToken cancellationToken) => db.Bins.SingleOrDefaultAsync(b => b.Id == id, cancellationToken);

    public async Task<bool> HoldsStockAsync(BinId id, CancellationToken cancellationToken) =>
        await db.Placements.AnyAsync(p => p.BinId == id && p.Quantity > 0, cancellationToken).ConfigureAwait(false)
        || await db.Serials.AnyAsync(s => s.BinId == id.Value, cancellationToken).ConfigureAwait(false);

    public void Add(Bin bin) => db.Bins.Add(bin);

    public async Task<IReadOnlyList<BinMove>> MovesAsync(WarehouseId store, CancellationToken cancellationToken) =>
        await db.BinMoves.AsNoTracking().Where(m => m.WarehouseId == store).OrderByDescending(m => m.MovedAt).ThenByDescending(m => m.Id).Take(BinMoving.ListLimit).ToListAsync(cancellationToken).ConfigureAwait(false);

    public void Add(BinMove move) => db.BinMoves.Add(move);

    public Task<bool> TrySaveAsync(CancellationToken cancellationToken) => db.TrySaveAsync(cancellationToken);
}
