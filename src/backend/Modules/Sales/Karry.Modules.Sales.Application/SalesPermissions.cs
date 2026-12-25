using Karry.SharedKernel.Authorization;
using Roles = Karry.SharedKernel.Authorization.DefaultRoles;

namespace Karry.Modules.Sales.Application;

/// <summary>
/// Sales permissions (ADR-0022, Phase 3 sub-phases §3.4). Customers are read by everyone who sells, weighs or invoices;
/// changing them, blocking them included, is the commercial side's.
/// </summary>
public static class SalesPermissions
{
    /// <summary>See customers (the weighbridge needs them to issue tickets).</summary>
    public const string CustomersRead = "sales.customers.read";

    /// <summary>Create and change customers, block and unblock them, set their credit limit (US-P3-SAL-01).</summary>
    public const string CustomersManage = "sales.customers.manage";

    /// <summary>A customer's credit limit: commercial data, masked for roles that do not need it.</summary>
    public const string CreditLimitField = "sales.customers.credit-limit";

    /// <summary>See products and price list versions (their prices are the sensitive field <see cref="UnitPriceField"/>).</summary>
    public const string ProductsRead = "sales.products.read";

    /// <summary>Create, change, archive and restore products (US-P3-SAL-02 AC1).</summary>
    public const string ProductsManage = "sales.products.manage";

    /// <summary>Create, change and withdraw price list versions (US-P3-SAL-02 AC2).</summary>
    public const string PricesManage = "sales.prices.manage";

    /// <summary>
    /// A unit price, wherever it appears (price lists, price previews): "sales.prices.read" of the plan is read access to
    /// this field; the weighmaster reads it (the ticket shows it), the site manager and the controller do not.
    /// </summary>
    public const string UnitPriceField = "sales.prices.unit-price";

    /// <summary>See sales orders and their progress (US-P3-SAL-03); the weighbridge offers a site's open orders.</summary>
    public const string OrdersRead = "sales.orders.read";

    /// <summary>Create and change orders, mark them fulfilled or cancel them, set the over-delivery tolerance (US-P3-SAL-03).</summary>
    public const string OrdersManage = "sales.orders.manage";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(OrdersRead, ScopeKind.Tenant, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Finance, Roles.Commercial, Roles.Controller, Roles.SiteManager, Roles.Weighmaster),
        new(OrdersManage, ScopeKind.Tenant, privileged: false, Roles.TenantAdmin, Roles.Commercial),
        new(CustomersRead, ScopeKind.Tenant, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Finance, Roles.Commercial, Roles.Controller, Roles.SiteManager, Roles.Weighmaster),
        new(CustomersManage, ScopeKind.Tenant, privileged: false, Roles.TenantAdmin, Roles.Commercial),
        new(ProductsRead, ScopeKind.Tenant, privileged: false,
            Roles.TenantAdmin, Roles.Executive, Roles.Finance, Roles.Commercial, Roles.Controller, Roles.SiteManager, Roles.Weighmaster),
        new(ProductsManage, ScopeKind.Tenant, privileged: false, Roles.TenantAdmin, Roles.Commercial),
        new(PricesManage, ScopeKind.Tenant, privileged: false, Roles.TenantAdmin, Roles.Commercial, Roles.Finance),
    ];

    public static IReadOnlyList<SensitiveFieldDefinition> SensitiveFields { get; } =
    [
        new(CreditLimitField, new Dictionary<string, FieldAccess>
        {
            [Roles.TenantAdmin] = FieldAccess.Write,
            [Roles.Commercial] = FieldAccess.Write,
            [Roles.Finance] = FieldAccess.Read,
            [Roles.Executive] = FieldAccess.Read,
        }),
        new(UnitPriceField, new Dictionary<string, FieldAccess>
        {
            [Roles.TenantAdmin] = FieldAccess.Write,
            [Roles.Commercial] = FieldAccess.Write,
            [Roles.Finance] = FieldAccess.Write,
            [Roles.Executive] = FieldAccess.Read,
            [Roles.Weighmaster] = FieldAccess.Read,
        }),
    ];
}
