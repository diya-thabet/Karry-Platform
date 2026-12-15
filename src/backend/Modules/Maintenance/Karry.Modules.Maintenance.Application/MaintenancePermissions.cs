using Karry.SharedKernel.Authorization;
using Roles = Karry.SharedKernel.Authorization.DefaultRoles;

namespace Karry.Modules.Maintenance.Application;

/// <summary>Maintenance permissions (ADR-0022, ADR-0055). The catalogue of parts is the company's, not a site's.</summary>
public static class MaintenancePermissions
{
    /// <summary>See the parts the company follows.</summary>
    public const string CatalogRead = "maintenance.catalog.read";

    /// <summary>Add, change, archive and restore parts (US-P4-MNT-01).</summary>
    public const string CatalogManage = "maintenance.catalog.manage";

    /// <summary>See what is fitted on a machine of one's sites (US-P4-MNT-02).</summary>
    public const string InstallationsRead = "maintenance.installations.read";

    /// <summary>Fit and remove parts on the machines of one's sites.</summary>
    public const string InstallationsManage = "maintenance.installations.manage";

    /// <summary>What a part cost: commercial data, masked for roles that do not need it.</summary>
    public const string CostField = "maintenance.installations.cost";

    /// <summary>See the procurement alerts of one's sites (US-P4-MNT-12).</summary>
    public const string AlertsRead = "maintenance.alerts.read";

    /// <summary>Acknowledge, order, receive or dismiss them.</summary>
    public const string AlertsManage = "maintenance.alerts.manage";

    /// <summary>See the work orders of one's sites (US-P4-MNT-08).</summary>
    public const string WorkOrdersRead = "maintenance.workorders.read";

    /// <summary>Ask for work on a machine.</summary>
    public const string WorkOrdersRequest = "maintenance.workorders.request";

    /// <summary>Approve, schedule, close or cancel a work order.</summary>
    public const string WorkOrdersManage = "maintenance.workorders.manage";

    /// <summary>Start, report on and complete a work order one is planned for.</summary>
    public const string WorkOrdersWork = "maintenance.workorders.work";

    /// <summary>Verify finished work, or send it back.</summary>
    public const string WorkOrdersVerify = "maintenance.workorders.verify";

    /// <summary>Keep the preventive plans: of a machine on one's sites, or (company-wide) of a machine type (US-P4-MNT-07).</summary>
    public const string PlansManage = "maintenance.plans.manage";

    /// <summary>Change the company's maintenance settings, such as the ordering buffer.</summary>
    public const string SettingsManage = "maintenance.settings.manage";

    /// <summary>What a work order cost: the hourly rate and the amounts (US-P4-MNT-10).</summary>
    public const string WorkOrderCostField = "maintenance.workorders.cost";

    public static IReadOnlyList<SensitiveFieldDefinition> SensitiveFields { get; } =
    [
        new(WorkOrderCostField, new Dictionary<string, FieldAccess>
        {
            [Roles.TenantAdmin] = FieldAccess.Write,
            [Roles.MaintenancePlanner] = FieldAccess.Write,
            [Roles.SiteManager] = FieldAccess.Read,
            [Roles.Executive] = FieldAccess.Read,
            [Roles.Finance] = FieldAccess.Read,
        }),
        new(CostField, new Dictionary<string, FieldAccess>
        {
            [Roles.TenantAdmin] = FieldAccess.Write,
            [Roles.MaintenancePlanner] = FieldAccess.Write,
            [Roles.SiteManager] = FieldAccess.Read,
            [Roles.Executive] = FieldAccess.Read,
            [Roles.Finance] = FieldAccess.Read,
        }),
    ];

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(InstallationsRead, ScopeKind.Site, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Finance, Roles.SiteManager, Roles.MaintenancePlanner, Roles.Mechanic, Roles.Storekeeper),
        new(InstallationsManage, ScopeKind.Site, privileged: false, Roles.TenantAdmin, Roles.SiteManager, Roles.MaintenancePlanner),
        new(AlertsRead, ScopeKind.Site, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Finance, Roles.SiteManager, Roles.MaintenancePlanner, Roles.Storekeeper),
        new(AlertsManage, ScopeKind.Site, privileged: false, Roles.TenantAdmin, Roles.SiteManager, Roles.MaintenancePlanner, Roles.Storekeeper),
        new(WorkOrdersRead, ScopeKind.Site, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Finance, Roles.SiteManager, Roles.MaintenancePlanner, Roles.Mechanic, Roles.Storekeeper),
        new(WorkOrdersRequest, ScopeKind.Site, privileged: false, Roles.TenantAdmin, Roles.SiteManager, Roles.MaintenancePlanner, Roles.Mechanic),
        new(WorkOrdersManage, ScopeKind.Site, privileged: false, Roles.TenantAdmin, Roles.SiteManager, Roles.MaintenancePlanner),
        new(WorkOrdersWork, ScopeKind.Site, privileged: false, Roles.TenantAdmin, Roles.SiteManager, Roles.MaintenancePlanner, Roles.Mechanic),
        new(WorkOrdersVerify, ScopeKind.Site, privileged: false, Roles.TenantAdmin, Roles.SiteManager, Roles.MaintenancePlanner),
        new(PlansManage, ScopeKind.Site, privileged: false, Roles.TenantAdmin, Roles.SiteManager, Roles.MaintenancePlanner),
        new(SettingsManage, ScopeKind.Tenant, privileged: false, Roles.TenantAdmin, Roles.MaintenancePlanner),
        new(CatalogRead, ScopeKind.Tenant, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.SiteManager, Roles.MaintenancePlanner, Roles.Mechanic, Roles.Storekeeper),
        new(CatalogManage, ScopeKind.Tenant, privileged: false, Roles.TenantAdmin, Roles.MaintenancePlanner),
    ];
}
