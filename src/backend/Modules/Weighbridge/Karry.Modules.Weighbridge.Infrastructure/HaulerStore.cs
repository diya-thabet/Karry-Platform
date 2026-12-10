using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Weighbridge.Infrastructure;

internal sealed class HaulerStore(WeighbridgeDbContext db) : IHaulerStore
{
    public Task<Hauler?> FindAsync(HaulerId id, CancellationToken cancellationToken) => db.Haulers.SingleOrDefaultAsync(h => h.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Hauler>> ListAsync(bool includeArchived, CancellationToken cancellationToken) =>
        await db.Haulers.AsNoTracking().Where(h => includeArchived || h.Status == RecordStatus.Active).ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<bool> TrySaveAsync(Hauler hauler, CancellationToken cancellationToken)
    {
        db.AddIfNew(hauler);
        return db.TrySaveChangesAsync(cancellationToken);
    }
}
