using Karry.BuildingBlocks.Sync;
using Karry.Modules.Fuel.Application;
using Karry.Modules.Fuel.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Fuel.Infrastructure;

internal sealed class DispenseStore(FuelDbContext db) : IDispenseStore
{
    public Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken) => db.JoinAsync(transaction, cancellationToken);

    public Task<FuelDispense?> FindAsync(DispenseId id, CancellationToken cancellationToken) =>
        db.Dispenses.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, cancellationToken);

    public async Task<IReadOnlyList<FuelDispense>> ListAsync(StorageId storage, int take, CancellationToken cancellationToken) =>
        await db.Dispenses.AsNoTracking().Where(d => d.StorageId == storage).OrderByDescending(d => d.At).ThenBy(d => d.Id)
            .Take(take).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task AddAsync(FuelDispense delivery, CancellationToken cancellationToken)
    {
        db.Dispenses.Add(delivery);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
