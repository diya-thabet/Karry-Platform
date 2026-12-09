using Karry.BuildingBlocks.Sync;
using Karry.Modules.Fuel.Application;
using Karry.Modules.Fuel.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Fuel.Infrastructure;

internal sealed class DipStore(FuelDbContext db) : IDipStore
{
    public Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken) => db.JoinAsync(transaction, cancellationToken);

    public Task<FuelDip?> FindAsync(DipId id, CancellationToken cancellationToken) =>
        db.Dips.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, cancellationToken);

    public async Task<IReadOnlyList<FuelDip>> ListAsync(StorageId storage, int take, CancellationToken cancellationToken) =>
        await db.Dips.AsNoTracking().Where(d => d.StorageId == storage).OrderByDescending(d => d.At).ThenBy(d => d.Id)
            .Take(take).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task AddAsync(FuelDip dip, CancellationToken cancellationToken)
    {
        db.Dips.Add(dip);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
