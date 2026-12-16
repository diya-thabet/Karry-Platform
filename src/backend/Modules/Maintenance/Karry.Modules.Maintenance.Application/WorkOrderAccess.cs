using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>Who may do what to which work order: the caller's sites and rights, and the company's numbering.</summary>
public sealed class WorkOrderAccess(ICallerAccess caller, ITenantContext tenant, TimeProvider clock)
{
    /// <summary>Each step: the permission it needs.</summary>
    private static readonly Dictionary<string, string> Needs = new(StringComparer.Ordinal)
    {
        ["approve"] = MaintenancePermissions.WorkOrdersManage,
        ["schedule"] = MaintenancePermissions.WorkOrdersManage,
        ["close"] = MaintenancePermissions.WorkOrdersManage,
        ["cancel"] = MaintenancePermissions.WorkOrdersManage,
        ["start"] = MaintenancePermissions.WorkOrdersWork,
        ["complete"] = MaintenancePermissions.WorkOrdersWork,
        ["report"] = MaintenancePermissions.WorkOrdersWork,
        [Costing] = MaintenancePermissions.WorkOrdersRead,
        ["verify"] = MaintenancePermissions.WorkOrdersVerify,
        ["rework"] = MaintenancePermissions.WorkOrdersVerify,
    };

    /// <summary>The step of entering what the work cost: needs the right to write the cost field on the site.</summary>
    public const string Costing = "costs";

    public Doer Me => new(clock, caller.Subject);

    public ScopeSet Seeing => caller.Current.ScopeOf(MaintenancePermissions.WorkOrdersRead);

    /// <summary>Why the caller may not take this step on this work order, or null when it may.</summary>
    public Error? Refused(WorkOrder? order, string action)
    {
        if (order is null || !Seeing.CoversSite(order.SiteId))
        {
            return WorkOrderOperations.NotFound;
        }

        if (!Knows(action))
        {
            return WorkOrder.ActionInvalid;
        }

        return MayDo(action, order) ? null : MachineRegistry.SiteForbidden;
    }

    /// <summary>Whether the caller may enter what this work order cost.</summary>
    public bool MayPrice(WorkOrder order) =>
        caller.Current.FieldAccessFor(MaintenancePermissions.WorkOrderCostField, order.SiteId) >= FieldAccess.Write;

    /// <summary>Whether the step exists at all.</summary>
    public static bool Knows(string action) => Needs.ContainsKey(action);

    /// <summary>The site the machine is on now.</summary>
    public Guid? SiteOf(AssetSummary machine) => machine.SiteAt(clock.GetUtcNow());

    /// <summary>The machine, when it is in service and on a site where the caller may ask for work.</summary>
    public async Task<Result<AssetSummary>> MachineAsync(IAssetDirectory machines, Guid? assetId, CancellationToken cancellationToken)
    {
        var found = assetId is { } id ? await machines.FindAsync(id, cancellationToken).ConfigureAwait(false) : null;
        if (found is null || !MayAsk(found))
        {
            return MachineRegistry.NotFound;
        }

        return found.Disposed ? WorkOrderOperations.MachineRetired : found;
    }

    private bool MayAsk(AssetSummary machine) =>
        SiteOf(machine) is { } site && caller.Current.ScopeOf(MaintenancePermissions.WorkOrdersRequest).CoversSite(site);

    /// <summary>
    /// Whether the caller may take this step on this work order: the right for its site; and for the work itself, being one
    /// of the mechanics it is planned for unless one manages the site.
    /// </summary>
    public bool MayDo(string action, WorkOrder order)
    {
        if (action == Costing)
        {
            return Seeing.CoversSite(order.SiteId) && MayPrice(order);
        }

        if (!Needs.TryGetValue(action, out var permission) || !caller.Current.ScopeOf(permission).CoversSite(order.SiteId))
        {
            return false;
        }

        var working = permission == MaintenancePermissions.WorkOrdersWork;
        var manages = caller.Current.ScopeOf(MaintenancePermissions.WorkOrdersManage).CoversSite(order.SiteId);
        return !working || manages || (caller.Subject is { } me && order.Plan?.Mechanics.Contains(me) == true);
    }

    public bool MayPlanOn(Guid siteId) => caller.Current.ScopeOf(MaintenancePermissions.WorkOrdersManage).CoversSite(siteId);

    /// <summary>Whether the caller plans work on the work order's site.</summary>
    public bool MayManage(WorkOrder order) => caller.Current.ScopeOf(MaintenancePermissions.WorkOrdersManage).CoversSite(order.SiteId);

    /// <summary>The request in its company's numbering: this year's next number.</summary>
    public async Task<NewWorkOrder> NumberedAsync(IWorkOrderStore store, WorkRequest request, CancellationToken cancellationToken)
    {
        var year = clock.GetUtcNow().Year;
        return new NewWorkOrder
        {
            Tenant = tenant.Current ?? throw new InvalidOperationException("Maintenance needs a tenant."),
            Year = year,
            Sequence = await store.NextSequenceAsync(year, cancellationToken).ConfigureAwait(false),
            Request = request,
        };
    }
}
