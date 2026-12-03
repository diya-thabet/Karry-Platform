using Karry.Modules.Materials.Contracts;
using Karry.Modules.Organization.Contracts;
using Karry.SharedKernel.Results;
using NodaTime;

namespace Karry.Modules.Sales.Application;

/// <summary>What a demo company sells at its weighbridge site: the site, the material sold, the currency and the price per tonne.</summary>
public sealed record DemoSale(string SiteCode, string MaterialCode, string Currency, decimal UnitPrice);

/// <summary>
/// A demo company's sales data for its weighbridge desk (P3.5 slice 9a): one product sold per tonne, one customer who may
/// load at the site, and the site's price list from today on the site's clock (a price list is never back-dated). For local and demo environments only (the host refuses
/// <c>seed-demo</c> in production); through the same operations as the API, so each is in the company's ledger. The
/// caller (a Tenant Admin named <c>seed-demo</c>) and the tenant are set by the host. Idempotent: a company that already
/// has a product is left as it is.
/// </summary>
public sealed class DemoSalesSeeder(ProductOperations products, CustomerOperations customers, PriceListOperations prices, IMaterialDirectory materials, ISiteDirectory sites)
{
    public const string ProductCode = "G-0/31.5";

    public const string CustomerCode = "CLI-001";

    public async Task<int> SeedAsync(DemoSale demo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(demo);
        if ((await products.ListAsync(includeArchived: true, cancellationToken).ConfigureAwait(false)).Count > 0)
        {
            return 0;
        }

        var site = (await sites.ListAsync(cancellationToken).ConfigureAwait(false)).Single(s => s.Code == demo.SiteCode);
        var material = (await materials.ListAsync(cancellationToken).ConfigureAwait(false)).Single(m => m.Code == demo.MaterialCode);
        var product = Created(await products.CreateAsync(new ProductInput(ProductCode, material.Name, material.Id, "t"), cancellationToken).ConfigureAwait(false), ProductCode);
        var customer = new CustomerInput(CustomerCode, "BTP Démo SARL", TaxId: null, Addresses: null, Contacts: null, PaymentTermsDays: 30, Basis: "t", [site.Id], CreditLimit: null);
        Created(await customers.CreateAsync(customer, cancellationToken).ConfigureAwait(false), CustomerCode);
        var today = SystemClock.Instance.GetCurrentInstant().InZone(DateTimeZoneProviders.Tzdb.GetZoneOrNull(site.TimeZone) ?? DateTimeZone.Utc).Date.ToDateOnly();
        var list = new PriceListInput(site.Id, CustomerId: null, demo.Currency, today, [new PriceLineInput(product.Id.Value, demo.UnitPrice)]);
        Created(await prices.CreateAsync(list, cancellationToken).ConfigureAwait(false), "price list");
        return 3;
    }

    private static T Created<T>(Result<T> result, string what) =>
        result.IsSuccess ? result.Value : throw new InvalidOperationException($"Demo {what}: {result.Error.Code}");
}
