using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Contracts;
using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Infrastructure;

/// <summary>What other modules may know of a work order. Parts are issued once the work is approved and until it is verified.</summary>
internal sealed class WorkOrderDirectory(IWorkOrderStore orders) : IWorkOrderDirectory
{
    internal static readonly WorkOrderStatus[] Open = [WorkOrderStatus.Approved, WorkOrderStatus.Scheduled, WorkOrderStatus.InProgress, WorkOrderStatus.Completed];

    public async Task<WorkOrderSummary?> FindAsync(Guid workOrderId, CancellationToken cancellationToken) =>
        await orders.FindAsync(new WorkOrderId(workOrderId), cancellationToken).ConfigureAwait(false) is { } order
            ? new WorkOrderSummary(order.Id.Value, order.Number, order.AssetId, order.SiteId, Open.Contains(order.Status))
            : null;
}
