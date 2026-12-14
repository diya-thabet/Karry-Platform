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

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(CatalogRead, ScopeKind.Tenant, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.SiteManager, Roles.MaintenancePlanner, Roles.Mechanic, Roles.Storekeeper),
        new(CatalogManage, ScopeKind.Tenant, privileged: false, Roles.TenantAdmin, Roles.MaintenancePlanner),
    ];
}
