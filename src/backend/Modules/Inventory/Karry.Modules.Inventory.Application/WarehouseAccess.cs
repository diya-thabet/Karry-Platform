using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Inventory.Domain;
using Karry.Modules.Organization.Contracts;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>Which stores the caller reaches, and what the company's plan allows of them.</summary>
public sealed class WarehouseAccess(ICallerAccess caller, ITenantContext tenant, ISiteDirectory sites, IEntitlementResolver plans)
{
    public static readonly Error SiteNotFound = Error.Validation("inventory.site_not_found", "Choose a site of the company that is in use.");

    public static readonly Error SiteForbidden = Error.Forbidden("inventory.site_forbidden", "You do not manage the stores of this site.");

    public bool Sees(Warehouse store) => Covers(InventoryPermissions.StoresRead, store);

    public bool Manages(Warehouse store) => Covers(InventoryPermissions.StoresManage, store);

    /// <summary>The site, when it is in use and the caller manages its stores.</summary>
    public async Task<Result<Guid>> ManagedSiteAsync(Guid siteId, CancellationToken cancellationToken)
    {
        if (await sites.FindAsync(siteId, cancellationToken).ConfigureAwait(false) is not { Archived: false })
        {
            return SiteNotFound;
        }

        return caller.Current.ScopeOf(InventoryPermissions.StoresManage).CoversSite(siteId) ? siteId : SiteForbidden;
    }

    public async Task<bool> SeveralStoresAsync(CancellationToken cancellationToken)
    {
        var company = tenant.Current ?? throw new InvalidOperationException("Inventory needs a tenant.");
        var entitlements = await plans.ResolveAsync(company, cancellationToken).ConfigureAwait(false);
        return entitlements.Features.Contains(Features.InventoryMultiStore);
    }

    private bool Covers(string permission, Warehouse store) => caller.Current.ScopeOf(permission).CoversWarehouse(store.Id.Value, store.SiteId);
}
