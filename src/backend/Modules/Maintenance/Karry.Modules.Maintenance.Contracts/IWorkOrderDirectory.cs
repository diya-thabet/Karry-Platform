namespace Karry.Modules.Maintenance.Contracts;

/// <summary>A work order as other modules see it: where and on which machine the work is, and whether parts may still be issued to it.</summary>
public sealed record WorkOrderSummary(Guid WorkOrderId, string Number, Guid AssetId, Guid SiteId, bool OpenForParts);

/// <summary>The current tenant's work orders, for other modules (Inventory issues parts to them). Read in the caller's unit of work (RLS).</summary>
public interface IWorkOrderDirectory
{
    Task<WorkOrderSummary?> FindAsync(Guid workOrderId, CancellationToken cancellationToken);
}
