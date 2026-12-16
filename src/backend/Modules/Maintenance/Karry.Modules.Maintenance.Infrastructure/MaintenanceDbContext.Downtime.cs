using Karry.Modules.Maintenance.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Maintenance.Infrastructure;

/// <summary>
/// Every way a work order changes (the portal's steps, a tablet's report, a breakdown) goes through this save, so its
/// downtime event is kept here, in the same transaction.
/// </summary>
public sealed partial class MaintenanceDbContext
{
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        await FollowDowntimeAsync(cancellationToken).ConfigureAwait(false);
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
    }

    private async Task FollowDowntimeAsync(CancellationToken cancellationToken)
    {
        var changed = ChangeTracker.Entries<WorkOrder>().Where(e => e.State is EntityState.Added or EntityState.Modified).Select(e => e.Entity).ToList();
        foreach (var order in changed)
        {
            var existing = await DowntimeEvents.SingleOrDefaultAsync(d => d.WorkOrderId == order.Id.Value, cancellationToken).ConfigureAwait(false);
            var downtime = WorkDowntime.Follow(order, existing);
            if (downtime is not null && existing is null)
            {
                DowntimeEvents.Add(downtime);
            }
        }
    }
}
