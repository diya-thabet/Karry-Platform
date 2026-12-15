using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Domain;

/// <summary>
/// The date a task's interval counts from on one machine until a round is accepted (US-P4-MNT-07): the day the plan first
/// saw the machine, or the day the planner says it was last done. Tenant-owned (RLS), one per task and machine.
/// </summary>
public sealed class PlanBaseline : ITenantOwned
{
    public PlanBaseline(TenantId tenantId, Guid planTaskId, Guid assetId, DateOnly since)
    {
        Id = Guid.CreateVersion7();
        TenantId = tenantId;
        PlanTaskId = planTaskId;
        AssetId = assetId;
        Since = since;
    }

    // EF Core
    private PlanBaseline()
    {
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public Guid PlanTaskId { get; private set; }

    public Guid AssetId { get; private set; }

    public DateOnly Since { get; private set; }

    public void MoveTo(DateOnly since) => Since = since;
}
