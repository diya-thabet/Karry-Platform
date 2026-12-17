using Karry.SharedKernel.Authorization;
using Roles = Karry.SharedKernel.Authorization.DefaultRoles;

namespace Karry.Modules.Inventory.Application;

/// <summary>Who may do what in Inventory (ADR-0022): stores are scoped to the site they stand on.</summary>
public static class InventoryPermissions
{
    public const string StoresRead = "inventory.stores.read";

    public const string StoresManage = "inventory.stores.manage";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(StoresRead, ScopeKind.Warehouse, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Finance, Roles.SiteManager, Roles.MaintenancePlanner, Roles.Storekeeper),
        new(StoresManage, ScopeKind.Warehouse, privileged: false, Roles.TenantAdmin, Roles.SiteManager),
    ];
}
