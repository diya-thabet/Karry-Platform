using Karry.BuildingBlocks.Sync;
using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Maintenance.Infrastructure;

/// <summary>The mechanics' reports, in the upload's transaction.</summary>
internal sealed class FieldWorkStore(MaintenanceDbContext db) : IFieldWorkStore
{
    public Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken) => db.JoinAsync(transaction, cancellationToken);

    public Task<WorkOrder?> FindOrderAsync(Guid workOrderId, CancellationToken cancellationToken) =>
        db.WorkOrders.SingleOrDefaultAsync(o => o.Id == new WorkOrderId(workOrderId), cancellationToken);

    public Task<bool> ExistsAsync(Guid reportId, CancellationToken cancellationToken) =>
        db.FieldReports.AnyAsync(r => r.Id == reportId, cancellationToken);

    public async Task AddAsync(FieldReport report, CancellationToken cancellationToken)
    {
        db.FieldReports.Add(report);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
