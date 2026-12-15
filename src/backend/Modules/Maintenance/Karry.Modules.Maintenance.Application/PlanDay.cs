using Karry.BuildingBlocks.Tenancy;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Application;

/// <summary>The company a plan is looked at for, and today on UTC dates (C-28): needs no signed-in person, so the nightly run can use it.</summary>
public sealed class PlanDay(ITenantContext tenant, TimeProvider clock)
{
    public TenantId Company => tenant.Current ?? throw new InvalidOperationException("Plans are kept in a tenant.");

    public DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public DateTimeOffset Now => clock.GetUtcNow();
}
