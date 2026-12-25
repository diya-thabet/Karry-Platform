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

    /// <summary>What a store holds and what it cost.</summary>
    public const string StockRead = "inventory.stock.read";

    public const string StockReceive = "inventory.stock.receive";

    /// <summary>Parts leaving a store for a work order or a machine.</summary>
    public const string StockIssue = "inventory.stock.issue";

    /// <summary>Preparing and dispatching goods for another store; receiving them is <see cref="StockReceive"/> there.</summary>
    public const string StockTransfer = "inventory.stock.transfer";

    /// <summary>Settling what was missing, damaged or extra when a transfer arrived (someone who neither sent nor received it).</summary>
    public const string TransfersSettle = "inventory.transfers.settle";

    /// <summary>Approving what a store held at the start (a second person, whoever submitted it).</summary>
    public const string StockApproveOpening = "inventory.stock.approve-opening";

    /// <summary>Asking for a correction of what a store holds.</summary>
    public const string StockAdjust = "inventory.stock.adjust";

    /// <summary>Approving a correction (a second person, whoever submitted it).</summary>
    public const string StockApproveAdjustment = "inventory.stock.approve-adjustment";

    /// <summary>Prices, values and average costs of stock.</summary>
    public static IReadOnlyList<SensitiveFieldDefinition> SensitiveFields { get; } =
    [
        new(Domain.StockRules.CostField, new Dictionary<string, FieldAccess>
        {
            [Roles.TenantAdmin] = FieldAccess.Write,
            [Roles.Finance] = FieldAccess.Write,
            [Roles.SiteManager] = FieldAccess.Write,
            [Roles.Storekeeper] = FieldAccess.Write,
            [Roles.Executive] = FieldAccess.Read,
            [Roles.MaintenancePlanner] = FieldAccess.Read,
        }),
    ];

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(StoresRead, ScopeKind.Warehouse, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Finance, Roles.SiteManager, Roles.MaintenancePlanner, Roles.Storekeeper),
        new(StoresManage, ScopeKind.Warehouse, privileged: false, Roles.TenantAdmin, Roles.SiteManager),
        new(StockRead, ScopeKind.Warehouse, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Finance, Roles.SiteManager, Roles.MaintenancePlanner, Roles.Storekeeper),
        new(StockReceive, ScopeKind.Warehouse, privileged: false, Roles.TenantAdmin, Roles.SiteManager, Roles.Storekeeper),
        new(StockIssue, ScopeKind.Warehouse, privileged: false, Roles.TenantAdmin, Roles.SiteManager, Roles.Storekeeper),
        new(StockTransfer, ScopeKind.Warehouse, privileged: false, Roles.TenantAdmin, Roles.SiteManager, Roles.Storekeeper),
        new(TransfersSettle, ScopeKind.Warehouse, privileged: false, Roles.TenantAdmin, Roles.SiteManager),
        new(StockApproveOpening, ScopeKind.Warehouse, privileged: false, Roles.TenantAdmin, Roles.Finance),
        new(StockAdjust, ScopeKind.Warehouse, privileged: false, Roles.TenantAdmin, Roles.SiteManager, Roles.Storekeeper),
        new(StockApproveAdjustment, ScopeKind.Warehouse, privileged: false, Roles.TenantAdmin, Roles.Finance),
        new(ItemsRead, ScopeKind.Site, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Finance, Roles.SiteManager, Roles.MaintenancePlanner, Roles.Mechanic, Roles.Storekeeper),
        new(ItemsManage, ScopeKind.Tenant, privileged: false, Roles.TenantAdmin, Roles.MaintenancePlanner, Roles.Storekeeper),
    ];
}
