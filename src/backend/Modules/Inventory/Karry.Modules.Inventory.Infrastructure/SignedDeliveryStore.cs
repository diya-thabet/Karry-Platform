using Karry.BuildingBlocks.Sync;
using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Inventory.Infrastructure;

internal sealed class SignedDeliveryStore(InventoryDbContext db) : ISignedDeliveryStore
{
    public Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken) => db.JoinAsync(transaction, cancellationToken);

    public Task<SignedDelivery?> FindAsync(SignedDeliveryId id, CancellationToken cancellationToken) =>
        db.SignedDeliveries.AsNoTracking().SingleOrDefaultAsync(delivery => delivery.Id == id, cancellationToken);

    public async Task<IReadOnlyList<DeliveryWaiting>> ListAsync(WarehouseId store, CancellationToken cancellationToken) =>
        await Pairs(db.WaitingDeliveries.AsNoTracking().Where(one => one.WarehouseId == store))
            .OrderBy(pair => pair.Waiting.Status).ThenByDescending(pair => pair.Waiting.OpenedAt)
            .Select(pair => new DeliveryWaiting(pair.Waiting, pair.Delivery))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<DeliveryWaiting?> FindWaitingAsync(SignedDeliveryId id, CancellationToken cancellationToken) =>
        await Pairs(db.WaitingDeliveries.Where(one => one.Id == id)).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) is { } pair ? new DeliveryWaiting(pair.Waiting, pair.Delivery) : null;

    public void Add(SignedDelivery delivery) => db.SignedDeliveries.Add(delivery);

    public void Add(WaitingDelivery waiting) => db.WaitingDeliveries.Add(waiting);

    private IQueryable<Pair> Pairs(IQueryable<WaitingDelivery> some) =>
        some.Join(db.SignedDeliveries, waiting => waiting.Id, delivery => delivery.Id, (waiting, delivery) => new Pair { Waiting = waiting, Delivery = delivery });

    private sealed class Pair
    {
        public required WaitingDelivery Waiting { get; init; }

        public required SignedDelivery Delivery { get; init; }
    }
}
