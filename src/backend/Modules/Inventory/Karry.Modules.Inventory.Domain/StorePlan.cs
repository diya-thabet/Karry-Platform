using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Domain;

/// <summary>
/// What a plan allows of stores (ADR-0056 §4): without several stores, one site or workshop store on each site. Stores
/// kept from a larger plan stay; only adding, restoring or making one central is refused.
/// A quarantine store does not count: it holds worn parts, not stock to use (ADR-0058 §7).
/// </summary>
public static class StorePlan
{
    public static readonly Error CentralNotInPlan = Error.Forbidden("inventory.central_not_in_plan", "A central store needs a plan with several stores.");

    public static readonly Error OneStorePerSite = Error.Forbidden("inventory.one_store_per_site", "This plan keeps one store on each site.");

    /// <param name="severalStores">The plan includes several stores.</param>
    /// <param name="kind">The kind the store would have.</param>
    /// <param name="siteHasAnother">Another active store, quarantine aside, already stands on the site.</param>
    public static Result<bool> Allows(bool severalStores, WarehouseKind kind, bool siteHasAnother)
    {
        if (severalStores || kind == WarehouseKind.Quarantine)
        {
            return true;
        }

        if (kind == WarehouseKind.Central)
        {
            return CentralNotInPlan;
        }

        return siteHasAnother ? OneStorePerSite : true;
    }
}
