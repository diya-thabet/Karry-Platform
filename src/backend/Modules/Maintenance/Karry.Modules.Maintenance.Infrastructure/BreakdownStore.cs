using Karry.BuildingBlocks.Sync;
using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Maintenance.Infrastructure;

/// <summary>Work orders made from the tablet, in the upload's transaction: the numbers are taken under a lock the transaction holds.</summary>
internal sealed class BreakdownStore(MaintenanceDbContext db) : IBreakdownStore
{
    public Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken) => db.JoinAsync(transaction, cancellationToken);

    public Task<WorkOrder?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.WorkOrders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == new WorkOrderId(id), cancellationToken);

    public async Task<int> NextSequenceAsync(int year, CancellationToken cancellationToken)
    {
        // One lock for the company's numbering of the year: the number is read after it is held, so a second upload waits
        // instead of failing on the unique index (which would abort the whole upload's transaction).
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended('maintenance.work_orders:' || current_setting('app.tenant_id', true) || ':' || {year}, 0))", cancellationToken).ConfigureAwait(false);
        return (await db.WorkOrders.Where(o => o.Year == year).MaxAsync(o => (int?)o.Sequence, cancellationToken).ConfigureAwait(false) ?? 0) + 1;
    }

    public async Task AddAsync(WorkOrder order, CancellationToken cancellationToken)
    {
        db.WorkOrders.Add(order);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
