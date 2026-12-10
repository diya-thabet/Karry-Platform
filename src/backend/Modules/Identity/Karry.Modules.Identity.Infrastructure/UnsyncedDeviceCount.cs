using Karry.Modules.Identity.Domain;
using Karry.Modules.Integrity.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Identity.Infrastructure;

/// <summary>The active devices not heard from for a day, for the integrity dashboard (US-P3-INT-01 AC1).</summary>
internal sealed class UnsyncedDeviceCount(IdentityDbContext db) : IDashboardCounts
{
    private static readonly TimeSpan Silent = TimeSpan.FromHours(24);

    public async Task<DashboardCount> CountAsync(DashboardScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var before = scope.Now - Silent;
        var devices = db.Devices.AsNoTracking().Where(d => d.Status == DeviceStatus.Active && (d.LastSeenAt == null || d.LastSeenAt < before));
        if (scope.Sites is { } sites)
        {
            devices = devices.Where(d => sites.Contains(d.SiteId));
        }

        return new DashboardCount(DashboardTiles.UnsyncedDevices, await devices.CountAsync(cancellationToken).ConfigureAwait(false));
    }
}
