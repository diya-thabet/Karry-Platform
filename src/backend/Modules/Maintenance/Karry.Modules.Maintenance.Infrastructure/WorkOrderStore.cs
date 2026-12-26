using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Karry.Modules.Maintenance.Infrastructure;

internal sealed class WorkOrderStore(MaintenanceDbContext db) : IWorkOrderStore
{
    public Task<WorkOrder?> FindAsync(WorkOrderId id, CancellationToken cancellationToken) =>
        db.WorkOrders.SingleOrDefaultAsync(o => o.Id == id, cancellationToken);

    public async Task<IReadOnlyList<WorkOrder>> ListAsync(WorkOrderFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var found = db.WorkOrders.AsNoTracking()
            .Where(o => (filter.Status == null || o.Status == filter.Status) && (filter.AssetId == null || o.AssetId == filter.AssetId));

        // In the query, before the limit: a site with a few old orders is not hidden behind another's many new ones.
        if (filter.Sites is { } sites)
        {
            found = found.Where(o => sites.Contains(o.SiteId));
        }

        return await found.OrderByDescending(o => o.RequestedAt).Take(filter.Take).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<WaitingWork>> WaitingAsync(CancellationToken cancellationToken) =>
        await db.WorkOrders.AsNoTracking()
            .Where(o => o.Status == WorkOrderStatus.Requested || o.Status == WorkOrderStatus.Approved || o.Status == WorkOrderStatus.Scheduled || o.Status == WorkOrderStatus.InProgress)
            .Select(o => new WaitingWork(o.SiteId, o.RequestedAt))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<WorkOrder>> OfPlanTasksAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(taskIds);
        return await db.WorkOrders.AsNoTracking().Where(o => o.PlanTaskId != null && taskIds.Contains(o.PlanTaskId.Value)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> NextSequenceAsync(int year, CancellationToken cancellationToken) =>
        (await db.WorkOrders.Where(o => o.Year == year).MaxAsync(o => (int?)o.Sequence, cancellationToken).ConfigureAwait(false) ?? 0) + 1;

    public async Task<bool> TrySaveAsync(WorkOrder order, CancellationToken cancellationToken)
    {
        if (db.Entry(order).State == EntityState.Detached)
        {
            db.WorkOrders.Add(order);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}
