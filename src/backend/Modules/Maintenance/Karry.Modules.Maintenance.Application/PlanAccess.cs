using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Application;

/// <summary>Who may see and keep which preventive plan: a plan of a type is the company's, a plan of a machine is its site's.</summary>
public sealed class PlanAccess(ICallerAccess caller, ITenantContext tenant, TimeProvider clock)
{
    public Doer Me => new(clock, caller.Subject);

    public TenantId Company => tenant.Current ?? throw new InvalidOperationException("Plans are kept in a tenant.");

    /// <summary>Today, on UTC dates.</summary>
    public DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    private ScopeSet Reading => caller.Current.ScopeOf(MaintenancePermissions.WorkOrdersRead);

    private ScopeSet Keeping => caller.Current.ScopeOf(MaintenancePermissions.PlansManage);

    /// <summary>The site a machine is on now.</summary>
    public Guid? SiteOf(AssetSummary machine) => machine.SiteAt(clock.GetUtcNow());

    /// <summary>Whether the caller sees the plan: any reader sees the plans of types; a machine's plan, its site's readers.</summary>
    public bool Sees(PreventivePlan plan) => !Reading.IsEmpty && (plan.SiteId is not { } site || Reading.CoversSite(site));

    /// <summary>Whether the caller sees what is due on the machine: it is on one of the sites the caller reads.</summary>
    public bool Sees(AssetSummary machine) => SiteOf(machine) is { } site && Reading.CoversSite(site);

    /// <summary>Whether the caller keeps the plan: for a type, company-wide; for a machine, on its site.</summary>
    public bool Keeps(PreventivePlan plan) => plan.SiteId is { } site ? Keeping.CoversSite(site) : Keeping.TenantWide;

    /// <summary>Whether the caller may keep a plan for this machine.</summary>
    public bool KeepsFor(AssetSummary machine) => SiteOf(machine) is { } site && Keeping.CoversSite(site);

    /// <summary>Whether the caller may keep the plans of machine types.</summary>
    public bool KeepsTypes => Keeping.TenantWide;
}
