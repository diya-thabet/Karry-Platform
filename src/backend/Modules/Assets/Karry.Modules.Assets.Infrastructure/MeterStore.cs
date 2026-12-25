using Karry.Modules.Assets.Application;
using Karry.Modules.Assets.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Assets.Infrastructure;

internal sealed class MeterStore(AssetsDbContext db) : IMeterStore
{
    public async Task<IReadOnlyList<Meter>> ListAsync(AssetId asset, CancellationToken cancellationToken) =>
        await db.Meters.AsNoTracking().Where(m => m.AssetId == asset).OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<Meter?> FindAsync(MeterId id, CancellationToken cancellationToken) =>
        db.Meters.SingleOrDefaultAsync(m => m.Id == id, cancellationToken);

    public void Add(Meter meter)
    {
        ArgumentNullException.ThrowIfNull(meter);
        db.Meters.Add(meter);
        Stage(meter);
    }

    public async Task<IReadOnlyList<Meter>> ForAssetsAsync(IReadOnlyCollection<AssetId> assets, CancellationToken cancellationToken) =>
        await db.Meters.Where(m => assets.Contains(m.AssetId)).OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).ToListAsync(cancellationToken).ConfigureAwait(false);

    public void Stage(Meter meter)
    {
        ArgumentNullException.ThrowIfNull(meter);
        db.MeterReadings.AddRange(meter.PendingReadings);
        db.MeterEvents.AddRange(meter.PendingEvents);
        meter.ClearPendingReadings();
    }

    public async Task<bool> TrySaveAsync(Meter meter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(meter);
        Stage(meter);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task<IReadOnlyList<MeterEvent>> EventsAsync(MeterId meter, CancellationToken cancellationToken) =>
        await db.MeterEvents.AsNoTracking().Where(e => e.MeterId == meter).OrderBy(e => e.OccurredAt).ThenBy(e => e.Id).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<MeterReading>> ReadingsAsync(MeterId meter, Guid? after, int take, CancellationToken cancellationToken)
    {
        var readings = db.MeterReadings.AsNoTracking().Where(r => r.MeterId == meter);
        if (after is { } cursor && await ReadAtAsync(readings, cursor, cancellationToken).ConfigureAwait(false) is { } readAt)
        {
            readings = readings.Where(r => r.ReadAt < readAt || (r.ReadAt == readAt && r.Id.CompareTo(cursor) < 0));
        }

        return await readings.OrderByDescending(r => r.ReadAt).ThenByDescending(r => r.Id).Take(take).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>When the reading a page starts after was read; null when it is not one of these.</summary>
    private static Task<DateTimeOffset?> ReadAtAsync(IQueryable<MeterReading> readings, Guid cursor, CancellationToken cancellationToken) =>
        readings.Where(r => r.Id == cursor).Select(r => (DateTimeOffset?)r.ReadAt).SingleOrDefaultAsync(cancellationToken);
}
