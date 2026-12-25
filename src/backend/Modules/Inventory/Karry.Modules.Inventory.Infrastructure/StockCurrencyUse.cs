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
    /// The sites with something worth money in another currency than <paramref name="currency"/>: in a store, or on the
    /// road (ADR-0060 §1), which counts for the site it left and the one it goes to since it may enter either.
    /// </summary>
    private IQueryable<Guid> SitesValuedInAnother(string currency)
    {
        var held = from balance in db.Balances
                   join store in db.Warehouses on balance.WarehouseId equals store.Id
                   where balance.Value != 0 && balance.Currency != currency
                   select store.SiteId;
        var open = db.Transit.Where(entry => entry.Currency != currency)
            .GroupBy(entry => entry.TransferId)
            .Where(entries => entries.Sum(entry => entry.Value) != 0)
            .Select(entries => entries.Key);
        var onTheRoad = from store in db.Warehouses
                        where db.Transfers.Any(transfer => open.Contains(transfer.Id) && (transfer.FromId == store.Id || transfer.ToId == store.Id))
                        select store.SiteId;
        return held.Union(onTheRoad);
    }
}
