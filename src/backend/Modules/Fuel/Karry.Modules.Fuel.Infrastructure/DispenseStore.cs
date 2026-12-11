using Karry.BuildingBlocks.Sync;
using Karry.Modules.Fuel.Application;
using Karry.Modules.Fuel.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Fuel.Infrastructure;

internal sealed class DispenseStore(FuelDbContext db) : IDispenseStore, IReportedRefuels
{
    public Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken) => db.JoinAsync(transaction, cancellationToken);

    public Task<FuelDispense?> FindAsync(DispenseId id, CancellationToken cancellationToken) =>
        db.Dispenses.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, cancellationToken);

    public async Task<IReadOnlyList<FuelDispense>> ListAsync(StorageId storage, int take, CancellationToken cancellationToken) =>
        await db.Dispenses.AsNoTracking().Where(d => d.StorageId == storage).OrderByDescending(d => d.At).ThenBy(d => d.Id)
            .Take(take).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<EarlierRefuel>> BeforeAsync(Guid assetId, DateTimeOffset until, int take, CancellationToken cancellationToken) =>
        await db.Dispenses.AsNoTracking().Where(d => d.AssetId == assetId && d.At < until).OrderByDescending(d => d.At).Take(take)
            .Select(d => new EarlierRefuel(d.At, d.Litres, d.MeterId, d.MeterReading)).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<RecordedRefuel>> SinceAsync(DateTimeOffset since, CancellationToken cancellationToken) =>
        await db.Dispenses.AsNoTracking().Where(d => d.At >= since).OrderBy(d => d.At).ThenBy(d => d.Id)
            .Select(d => new RecordedRefuel { Id = d.Id.Value, AssetId = d.AssetId, StorageId = d.StorageId.Value, At = d.At, Litres = d.Litres, ReceivedAt = d.ReceivedAt, MeterId = d.MeterId, MeterReading = d.MeterReading })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<RecordedRefuel>> ReceivedBeforeAsync(DateTimeOffset instant, CancellationToken cancellationToken) =>
        await db.Dispenses.AsNoTracking().Where(d => d.ReceivedAt < instant).OrderBy(d => d.At).ThenBy(d => d.Id)
            .Select(d => new RecordedRefuel { Id = d.Id.Value, AssetId = d.AssetId, StorageId = d.StorageId.Value, At = d.At, Litres = d.Litres, ReceivedAt = d.ReceivedAt, MeterId = d.MeterId, MeterReading = d.MeterReading })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task AddAsync(FuelDispense delivery, CancellationToken cancellationToken)
    {
        db.Dispenses.Add(delivery);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
