using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Maintenance.Infrastructure;

internal sealed class DowntimeStore(MaintenanceDbContext db) : IDowntimeStore
{
    public Task<DowntimeEvent?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.DowntimeEvents.SingleOrDefaultAsync(d => d.Id == id, cancellationToken);

    public async Task<IReadOnlyList<DowntimeEvent>> OfAssetAsync(Guid assetId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
        await db.DowntimeEvents.AsNoTracking()
            .Where(d => d.AssetId == assetId && d.StartedAt < to && (d.EndedAt == null || d.EndedAt > from))
            .OrderByDescending(d => d.StartedAt)
            .Take(1000)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task AddAsync(DowntimeEvent downtime, CancellationToken cancellationToken) =>
        await db.DowntimeEvents.AddAsync(downtime, cancellationToken).ConfigureAwait(false);

    public Task SaveAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);
}
