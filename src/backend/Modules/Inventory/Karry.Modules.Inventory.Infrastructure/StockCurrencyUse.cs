using Karry.Modules.Organization.Contracts;
using Karry.Modules.Tenancy.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Inventory.Infrastructure;

/// <summary>
/// Answers Organization and Tenancy before a currency changes (ADR-0060 §14): stock worth money keeps the currency it was
/// valued in, and no rate is guessed. Archived stores and sites count too: they can be restored with their stock.
/// </summary>
internal sealed class StockCurrencyUse(InventoryDbContext db, ISiteCurrencies currencies) : ISiteCurrencyUse, ICompanyCurrencyUse
{
    public Task<bool> IsValuedInAnotherAsync(Guid siteId, string currency, CancellationToken cancellationToken) =>
        SitesValuedInAnother(currency).AnyAsync(site => site == siteId, cancellationToken);

    /// <summary>Only the sites without a currency of their own follow the company's.</summary>
    public async Task<bool> IsValuedInAnotherAsync(string currency, CancellationToken cancellationToken)
    {
        foreach (var site in await SitesValuedInAnother(currency).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await currencies.OfSiteAsync(site, cancellationToken).ConfigureAwait(false) is null)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The sites with something worth money in another currency than <paramref name="currency"/>. Goods on the road
    /// (ADR-0060 §1) are to be added here, for the site they left and the site they go to: both questions read this.
    /// </summary>
    private IQueryable<Guid> SitesValuedInAnother(string currency) =>
        from balance in db.Balances
        join store in db.Warehouses on balance.WarehouseId equals store.Id
        where balance.Value != 0 && balance.Currency != currency
        select store.SiteId;
}
