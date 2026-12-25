using System.Globalization;
using System.Net;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using static Karry.Modules.Sales.Tests.SalesCalls;

namespace Karry.Modules.Sales.Tests;

/// <summary>
/// Products and price lists over HTTP (US-P3-SAL-02, ADR-0042): a product is a sold fraction of the company; versions
/// per site and per customer from a date on the company's clock; the price on a date answered by one call; unit prices
/// masked for roles that may not read them.
/// </summary>
[Trait("Story", "US-P3-SAL-02")]
public sealed class ProductsAndPricesApiTests(SalesHost host) : IClassFixture<SalesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The tenant's clock is UTC (the default): its today is the UTC date.
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Day(int days) => Today.AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string At(int days) => Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(days).ToString("O", CultureInfo.InvariantCulture));

    private static object PriceList(Guid site, Guid? customer, int startsInDays, params (Guid Product, decimal Price)[] lines) => new
    {
        siteId = site,
        customerId = customer,
        currency = "tnd",
        effectiveFrom = Day(startsInDays),
        lines = lines.Select(l => new { productId = l.Product, unitPrice = l.Price }).ToArray(),
    };

    [Fact]
    [Trait("TestCase", "TC-P3-SAL-002")]
    public async Task The_price_on_a_date_comes_from_the_customer_version_then_the_site_version_then_none()
    {
        var (tenant, token) = await host.CompanyAsync();
        var site = await host.SiteAsync(token, "NORD");
        var gravel = await ProductAsync(token, "G-8/16", await host.FractionAsync(token, "MAT-816"));
        var sand = await ProductAsync(token, "SAB-0/4", await host.FractionAsync(token, "MAT-04"));
        var customer = await CustomerAsync(token);

        (await host.SendAsync(ApiCall.Post(PriceLists, PriceList(site, null, 0, (gravel, 30m))) with { Token = token })).StatusCode.Should().Be(HttpStatusCode.Created);
        var own = await host.SendAsync(ApiCall.Post(PriceLists, PriceList(site, customer, 3, (gravel, 27.5m))) with { Token = token });
        own.StatusCode.Should().Be(HttpStatusCode.Created);
        var ownList = (await Json(own)).GetProperty("id").GetGuid();

        var beforeOwn = await Json(await host.SendAsync(ApiCall.Get($"/api/v1/sales/prices?siteId={site}&productId={gravel}&customerId={customer}&at={At(1)}") with { Token = token }));
        beforeOwn.GetProperty("unitPrice").GetDecimal().Should().Be(30m);
        beforeOwn.GetProperty("source").GetString().Should().Be("site");
        beforeOwn.GetProperty("currency").GetString().Should().Be("TND");
        beforeOwn.GetProperty("saleUnit").GetString().Should().Be("t");

        var withOwn = await Json(await host.SendAsync(ApiCall.Get($"/api/v1/sales/prices?siteId={site}&productId={gravel}&customerId={customer}&at={At(3)}") with { Token = token }));
        withOwn.GetProperty("unitPrice").GetDecimal().Should().Be(27.5m);
        withOwn.GetProperty("source").GetString().Should().Be("customer");
        withOwn.GetProperty("priceListId").GetGuid().Should().Be(ownList);
        withOwn.GetProperty("effectiveFrom").GetString().Should().Be(Day(3));

        var none = await host.SendAsync(ApiCall.Get($"/api/v1/sales/prices?siteId={site}&productId={sand}&customerId={customer}") with { Token = token });
        none.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Error(none)).Should().Be("sales.no_price");

        (await host.LedgerAsync(tenant)).Should().Be(
            "sales.product_created.v1,sales.product_created.v1,sales.customer_created.v1,sales.price_list_created.v1,sales.price_list_created.v1");
    }

    [Fact]
    [Trait("Story", "US-P3-WB-01")]
    public async Task A_weighbridge_desk_downloads_the_customers_the_products_and_its_site_s_prices_and_a_field_tablet_none()
    {
        var (tenant, token) = await host.CompanyAsync();
        var site = await host.SiteAsync(token, "NORD");
        var gravel = await ProductAsync(token, "G-8/16", await host.FractionAsync(token, "MAT-816"));
        var customer = await CustomerAsync(token);
        foreach (var (starts, price) in new[] { (0, 30m), (2, 31m) })
        {
            (await host.SendAsync(ApiCall.Post(PriceLists, PriceList(site, null, starts, (gravel, price))) with { Token = token })).StatusCode.Should().Be(HttpStatusCode.Created);
        }

        var desk = await DeskChangesAsync(tenant, new BuildingBlocks.Sync.SyncScope(Guid.NewGuid(), site) { Role = "weighbridge" }, null);
        var field = await DeskChangesAsync(tenant, new BuildingBlocks.Sync.SyncScope(Guid.NewGuid(), site), null);
        (await host.SendAsync(ApiCall.Post($"{Products}/{gravel}/archive") with { Token = token })).IsSuccessStatusCode.Should().BeTrue();
        var delta = await DeskChangesAsync(tenant, new BuildingBlocks.Sync.SyncScope(Guid.NewGuid(), site) { Role = "weighbridge" }, DateTimeOffset.UtcNow.AddMinutes(-5));

        desk.Select(d => d.Name).Should().Equal("customers", "products", "prices");
        desk[0].Upserts.Cast<Infrastructure.CustomerSyncRow>().Single().Id.Should().Be(customer, "a customer of every site loads here");
        desk[1].Upserts.Cast<Infrastructure.ProductSyncRow>().Single().SaleUnit.Should().Be("t");
        var prices = desk[2].Upserts.Cast<Infrastructure.PriceSyncRow>().ToList();
        prices.Select(p => p.EffectiveFrom).Should().Equal(Today, Today.AddDays(2));
        prices[0].Lines.Single().UnitPrice.Should().Be(30m);
        desk[2].Replace.Should().BeTrue();
        field.Should().BeEmpty("a field tablet gets none of the desk's collections");
        delta[1].Removes.Should().Equal(gravel);
        delta[1].Upserts.Should().BeEmpty();
    }

    private async Task<IReadOnlyList<BuildingBlocks.Sync.SyncDelta>> DeskChangesAsync(Guid tenant, BuildingBlocks.Sync.SyncScope scope, DateTimeOffset? since)
    {
        await using var services = host.ScopeOf(tenant);
        var source = services.ServiceProvider.GetServices<BuildingBlocks.Sync.ISyncSource>().Single(s => s.GetType().Name == "DeskSalesSync");
        return await source.ChangesAsync(scope, since, Ct);
    }

    [Fact]
    public async Task A_version_changes_or_is_withdrawn_only_before_it_comes_into_force()
    {
        var (_, token) = await host.CompanyAsync();
        var site = await host.SiteAsync(token, "SUD");
        var gravel = await ProductAsync(token, "G-8/16", await host.FractionAsync(token, "MAT-816"));

        var current = await Json(await host.SendAsync(ApiCall.Post(PriceLists, PriceList(site, null, 0, (gravel, 30m))) with { Token = token }));
        current.GetProperty("inForce").GetBoolean().Should().BeTrue();
        var inForce = await host.SendAsync(ApiCall.Put($"{PriceLists}/{current.GetProperty("id").GetGuid()}/lines", new { lines = new[] { new { productId = gravel, unitPrice = 31m } } }) with { Token = token });
        inForce.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Error(inForce)).Should().Be("sales.price_list_in_force");

        var next = await Json(await host.SendAsync(ApiCall.Post(PriceLists, PriceList(site, null, 7, (gravel, 33m))) with { Token = token }));
        next.GetProperty("inForce").GetBoolean().Should().BeFalse();
        var nextId = next.GetProperty("id").GetGuid();
        var changed = await host.SendAsync(ApiCall.Put($"{PriceLists}/{nextId}/lines", new { lines = new[] { new { productId = gravel, unitPrice = 32.75m } } }) with { Token = token, IfMatch = next.GetProperty("version").GetString() });
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(changed)).GetProperty("lines")[0].GetProperty("unitPrice").GetDecimal().Should().Be(32.75m);
        (await host.SendAsync(ApiCall.Put($"{PriceLists}/{nextId}/lines", new { lines = new[] { new { productId = gravel, unitPrice = 34m } } }) with { Token = token, IfMatch = next.GetProperty("version").GetString() }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict, "the form was filled from an older version");

        var sameStart = await host.SendAsync(ApiCall.Post(PriceLists, PriceList(site, null, 7, (gravel, 35m))) with { Token = token });
        sameStart.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Error(sameStart)).Should().Be("sales.price_list_same_start");

        (await Json(await host.SendAsync(ApiCall.Post($"{PriceLists}/{nextId}/withdraw") with { Token = token }))).GetProperty("status").GetString().Should().Be("withdrawn");
        (await host.SendAsync(ApiCall.Post(PriceLists, PriceList(site, null, 7, (gravel, 35m))) with { Token = token }))
            .StatusCode.Should().Be(HttpStatusCode.Created, "a withdrawn version frees its start day");

        var backDated = await host.SendAsync(ApiCall.Post(PriceLists, PriceList(site, null, -1, (gravel, 29m))) with { Token = token });
        backDated.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Error(backDated)).Should().Be("sales.price_list_back_dated");

        (await Items(await host.SendAsync(ApiCall.Get($"{PriceLists}?siteId={site}&siteOnly=true") with { Token = token }))).Should().HaveCount(3);
    }

    [Fact]
    [Trait("TestCase", "TC-P3-SAL-003")]
    public async Task Unit_prices_are_masked_for_the_site_manager_and_read_only_for_the_weighmaster()
    {
        var (tenant, token) = await host.CompanyAsync();
        var site = await host.SiteAsync(token, "EST");
        var gravel = await ProductAsync(token, "G-8/16", await host.FractionAsync(token, "MAT-816"));
        var list = (await Json(await host.SendAsync(ApiCall.Post(PriceLists, PriceList(site, null, 0, (gravel, 30m))) with { Token = token }))).GetProperty("id").GetGuid();
        var manager = TestTokens.ForTenant(tenant, SalesHost.SiteManager);

        var seen = await Json(await host.SendAsync(ApiCall.Get($"{PriceLists}/{list}") with { Token = manager }));
        var line = seen.GetProperty("lines")[0];
        line.TryGetProperty("unitPrice", out _).Should().BeFalse("the value never leaves the server");
        line.GetProperty("maskedFields").EnumerateArray().Select(f => f.GetString()).Should().Contain("unitPrice");
        var quote = await Json(await host.SendAsync(ApiCall.Get($"/api/v1/sales/prices?siteId={site}&productId={gravel}") with { Token = manager }));
        quote.TryGetProperty("unitPrice", out _).Should().BeFalse();
        quote.GetProperty("source").GetString().Should().Be("site", "the rest of the answer is not sensitive");

        var weighmaster = TestTokens.ForTenant(tenant, SalesHost.Weighmaster);
        (await Json(await host.SendAsync(ApiCall.Get($"/api/v1/sales/prices?siteId={site}&productId={gravel}") with { Token = weighmaster })))
            .GetProperty("unitPrice").GetDecimal().Should().Be(30m, "the ticket shows the price");
        (await host.SendAsync(ApiCall.Post(PriceLists, PriceList(site, null, 2, (gravel, 1m))) with { Token = weighmaster }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await host.SendAsync(ApiCall.Post(PriceLists, PriceList(site, null, 2, (gravel, 31m))) with { Token = TestTokens.ForTenant(tenant, SalesHost.Finance) }))
            .StatusCode.Should().Be(HttpStatusCode.Created, "finance manages prices");
    }

    [Fact]
    public async Task A_product_is_a_sold_fraction_and_an_archived_product_gets_no_new_price()
    {
        var (tenant, token) = await host.CompanyAsync();
        var site = await host.SiteAsync(token, "OUEST");
        var rock = await host.RawRockAsync(token);
        var fraction = await host.FractionAsync(token, "MAT-816");

        var refused = await host.SendAsync(ApiCall.Post(Products, new { code = "BRUT", name = "Tout-venant", materialId = rock, saleUnit = "t" }) with { Token = token });
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Error(refused)).Should().Be("sales.product_material_not_sold");

        var created = await Json(await host.SendAsync(ApiCall.Post(Products, new { code = "g-8/16", name = " Gravier 8/16 ", materialId = fraction, saleUnit = "m3-loose" }) with { Token = token }));
        created.GetProperty("code").GetString().Should().Be("G-8/16");
        created.GetProperty("name").GetString().Should().Be("Gravier 8/16");
        created.GetProperty("saleUnit").GetString().Should().Be("m3-loose");
        var id = created.GetProperty("id").GetGuid();
        (await host.SendAsync(ApiCall.Post(Products, new { code = "G-8/16", name = "Autre", materialId = fraction }) with { Token = token }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict, "the code is taken");

        var renamed = await host.SendAsync(ApiCall.Put($"{Products}/{id}", new { name = "Gravier concassé 8/16", materialId = fraction, saleUnit = "t" }) with { Token = token, IfMatch = created.GetProperty("version").GetString() });
        renamed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(renamed)).GetProperty("saleUnit").GetString().Should().Be("t");

        (await Json(await host.SendAsync(ApiCall.Post($"{Products}/{id}/archive") with { Token = token }))).GetProperty("status").GetString().Should().Be("archived");
        (await Items(await host.SendAsync(ApiCall.Get(Products) with { Token = token }))).Should().BeEmpty();
        (await Items(await host.SendAsync(ApiCall.Get(Products + "?includeArchived=true") with { Token = token }))).Should().ContainSingle();
        var unpriced = await host.SendAsync(ApiCall.Post(PriceLists, PriceList(site, null, 0, (id, 30m))) with { Token = token });
        unpriced.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Error(unpriced)).Should().Be("sales.price_list_product_unknown");

        (await Json(await host.SendAsync(ApiCall.Post($"{Products}/{id}/restore") with { Token = token }))).GetProperty("status").GetString().Should().Be("active");
        (await host.LedgerAsync(tenant)).Should().Be(
            "sales.product_created.v1,sales.product_changed.v1,sales.product_archived.v1,sales.product_restored.v1");
    }

    [Fact]
    public async Task Another_company_cannot_price_with_my_site_or_my_product()
    {
        var (_, mine) = await host.CompanyAsync();
        var site = await host.SiteAsync(mine, "NORD");
        var gravel = await ProductAsync(mine, "G-8/16", await host.FractionAsync(mine, "MAT-816"));
        var (_, theirs) = await host.CompanyAsync();
        var theirSite = await host.SiteAsync(theirs, "NORD");

        var foreignSite = await host.SendAsync(ApiCall.Post(PriceLists, PriceList(site, null, 0, (gravel, 1m))) with { Token = theirs });
        (await Error(foreignSite)).Should().Be("sales.price_list_site_unknown");
        var foreignProduct = await host.SendAsync(ApiCall.Post(PriceLists, PriceList(theirSite, null, 0, (gravel, 1m))) with { Token = theirs });
        (await Error(foreignProduct)).Should().Be("sales.price_list_product_unknown");
        (await host.SendAsync(ApiCall.Get($"{Products}/{gravel}") with { Token = theirs })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_weighbridge_reads_a_customer_blocked_or_not_with_its_basis_and_a_product_with_its_material()
    {
        var (tenant, token) = await host.CompanyAsync();
        var fraction = await host.FractionAsync(token, "G-8/16");
        var product = await ProductAsync(token, "G-8/16", fraction);
        var customer = await CustomerAsync(token);
        await using var scope = host.ScopeOf(tenant);
        var directory = scope.ServiceProvider.GetRequiredService<Contracts.ISalesDirectory>();

        (await directory.CustomerAsync(customer, Ct)).Should().Be(new Contracts.CustomerSummary(customer, "CLI-1", Blocked: false, "t") { LegalName = "Bâtisseurs du Cap" }, "a ticket prints its name");
        (await directory.ProductAsync(product, Ct)).Should().Be(new Contracts.ProductSummary(product, "Produit G-8/16", fraction, "t"));
        (await directory.CustomerAsync(Guid.CreateVersion7(), Ct)).Should().BeNull();
        (await directory.ProductAsync(Guid.CreateVersion7(), Ct)).Should().BeNull();

        (await host.SendAsync(ApiCall.Post($"{Customers}/{customer}/block", new { reason = "Factures impayées" }) with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK);
        await using var later = host.ScopeOf(tenant);
        (await later.ServiceProvider.GetRequiredService<Contracts.ISalesDirectory>().CustomerAsync(customer, Ct))!.Blocked.Should().BeTrue();
    }

    private Task<Guid> ProductAsync(string token, string code, Guid material) =>
        host.ProductAsync(token, new { code, name = $"Produit {code}", materialId = material, saleUnit = "t" });

    private Task<Guid> CustomerAsync(string token) =>
        host.CreatedAsync(token, ApiCall.Post(Customers, new { code = "CLI-1", legalName = "Bâtisseurs du Cap" }));
}
