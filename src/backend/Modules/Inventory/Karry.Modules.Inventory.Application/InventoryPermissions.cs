using Karry.SharedKernel.Authorization;
using Roles = Karry.SharedKernel.Authorization.DefaultRoles;

namespace Karry.Modules.Inventory.Application;

/// <summary>Who may do what in Inventory (ADR-0022): stores are scoped to the site they stand on.</summary>
public static class InventoryPermissions
{
    public const string StoresRead = "inventory.stores.read";

    public const string StoresManage = "inventory.stores.manage";

    public const string ItemsRead = "inventory.items.read";

    /// <summary>The item list is the whole company's, so only a company-wide role changes it.</summary>
    public const string ItemsManage = "inventory.items.manage";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(StoresRead, ScopeKind.Warehouse, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Finance, Roles.SiteManager, Roles.MaintenancePlanner, Roles.Storekeeper),
        new(StoresManage, ScopeKind.Warehouse, privileged: false, Roles.TenantAdmin, Roles.SiteManager),
        new(ItemsRead, ScopeKind.Site, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Finance, Roles.SiteManager, Roles.MaintenancePlanner, Roles.Mechanic, Roles.Storekeeper),
        new(ItemsManage, ScopeKind.Tenant, privileged: false, Roles.TenantAdmin, Roles.MaintenancePlanner, Roles.Storekeeper),
    ];
}
