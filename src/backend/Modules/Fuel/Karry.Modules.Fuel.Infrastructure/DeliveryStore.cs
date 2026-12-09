using Karry.BuildingBlocks.Sync;
using Karry.Modules.Fuel.Application;
using Karry.Modules.Fuel.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Fuel.Infrastructure;

internal sealed class DeliveryStore(FuelDbContext db) : IDeliveryStore
{
    public Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken) => db.JoinAsync(transaction, cancellationToken);

    public Task<FuelDelivery?> FindAsync(DeliveryId id, CancellationToken cancellationToken) =>
        db.Deliveries.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, cancellationToken);

    public async Task<IReadOnlyList<FuelDelivery>> ListAsync(StorageId storage, int take, CancellationToken cancellationToken) =>
        await db.Deliveries.AsNoTracking().Where(d => d.StorageId == storage).OrderByDescending(d => d.At).ThenBy(d => d.Id)
            .Take(take).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task AddAsync(FuelDelivery delivery, CancellationToken cancellationToken)
    {
        db.Deliveries.Add(delivery);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
