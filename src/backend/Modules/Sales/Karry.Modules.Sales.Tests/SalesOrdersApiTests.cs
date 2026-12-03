using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Weighbridge.Contracts;
using Karry.Testing;
using Npgsql;

namespace Karry.Modules.Sales.Tests;

/// <summary>
/// Sales orders over HTTP (US-P3-SAL-03, ADR-0051 §5): written in the customer's unit, changed while open, fulfilled or
/// cancelled by a person; progress is what the weighbridge's counted tickets delivered, warned past the tolerance.
/// </summary>
[Trait("Story", "US-P3-SAL-03")]
public sealed class SalesOrdersApiTests(SalesHost host) : IClassFixture<SalesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Day(int days) =>
        DateOnly.FromDateTime(DateTime.UtcNow).AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static object Order(Company company, decimal quantity, string? reference = null) => new
    {
        customerId = company.Customer,
        siteId = company.Site,
        productId = company.Product,
        quantity,
        deliverFrom = Day(0),
        deliverTo = Day(14),
        reference,
    };

    [Fact]
    public async Task An_order_is_written_in_the_customer_s_unit_listed_by_site_and_status_and_ledgered()
    {
        var company = await CompanyAsync(basis: "m3-loose");

        var created = await SendAsync(HttpMethod.Post, "/api/v1/sales/orders", company.Token, Order(company, 120.5m, " BC-2026-118 "));

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var order = await Json(created);
        order.GetProperty("unit").GetString().Should().Be("m3-loose");
        order.GetProperty("quantity").GetDecimal().Should().Be(120.5m);
        order.GetProperty("reference").GetString().Should().Be("BC-2026-118");
        order.GetProperty("status").GetString().Should().Be("open");
        order.GetProperty("delivered").GetDecimal().Should().Be(0m);
        var open = await Items(await SendAsync(HttpMethod.Get, $"/api/v1/sales/orders?siteId={company.Site}&status=open", company.Token));
        open.Select(o => o.GetProperty("id").GetGuid()).Should().Equal(order.GetProperty("id").GetGuid());
        (await Items(await SendAsync(HttpMethod.Get, "/api/v1/sales/orders?status=fulfilled", company.Token))).Should().BeEmpty();
        (await SendAsync(HttpMethod.Get, "/api/v1/sales/orders?status=late", company.Token)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await LedgerAsync(company.Tenant)).Should().EndWith("sales.order_created.v1");
    }

    [Fact]
    [Trait("TestCase", "TC-P3-SAL-005")]
    public async Task Progress_is_what_the_counted_tickets_delivered_and_warns_past_the_company_s_tolerance()
    {
        var company = await CompanyAsync(basis: "t");
        var id = (await Json(await SendAsync(HttpMethod.Post, "/api/v1/sales/orders", company.Token, Order(company, 100m)))).GetProperty("id").GetGuid();

        host.Progress.Set(id, new OrderDelivered(Tickets: 4, Tonnes: 108m, CubicMetresLoose: 72m));
        var within = await Json(await SendAsync(HttpMethod.Get, $"/api/v1/sales/orders/{id}", company.Token));
        within.GetProperty("status").GetString().Should().Be("in_progress");
        within.GetProperty("delivered").GetDecimal().Should().Be(108m);
        within.GetProperty("tickets").GetInt32().Should().Be(4);
        within.GetProperty("overTolerance").GetBoolean().Should().BeFalse();

        host.Progress.Set(id, new OrderDelivered(Tickets: 5, Tonnes: 110.001m, CubicMetresLoose: 0m));
        (await Json(await SendAsync(HttpMethod.Get, $"/api/v1/sales/orders/{id}", company.Token))).GetProperty("overTolerance").GetBoolean().Should().BeTrue();

        var set = await SendAsync(HttpMethod.Put, "/api/v1/sales/settings/order-tolerance", company.Token, new { orderTolerancePercent = 12.5m });
        set.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(await SendAsync(HttpMethod.Get, $"/api/v1/sales/orders/{id}", company.Token))).GetProperty("overTolerance").GetBoolean().Should().BeFalse();
        (await Json(await SendAsync(HttpMethod.Get, "/api/v1/sales/settings", company.Token))).GetProperty("orderTolerancePercent").GetDecimal().Should().Be(12.5m);
        (await ProblemCodeAsync(await SendAsync(HttpMethod.Put, "/api/v1/sales/settings/order-tolerance", company.Token, new { orderTolerancePercent = 100.5m })))
            .Should().Be("sales.order_tolerance_invalid");
        (await LedgerAsync(company.Tenant)).Should().EndWith("sales.order_created.v1,sales.order_tolerance_set.v1");
    }

    [Fact]
    public async Task An_open_order_changes_on_the_version_read_and_a_fulfilled_one_no_longer_changes()
    {
        var company = await CompanyAsync(basis: "t");
        var created = await Json(await SendAsync(HttpMethod.Post, "/api/v1/sales/orders", company.Token, Order(company, 100m)));
        var id = created.GetProperty("id").GetGuid();
        var version = created.GetProperty("version").GetString();

        var changed = await SendAsync(HttpMethod.Put, $"/api/v1/sales/orders/{id}", company.Token, Order(company, 150m), version);
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(changed)).GetProperty("quantity").GetDecimal().Should().Be(150m);
        (await SendAsync(HttpMethod.Put, $"/api/v1/sales/orders/{id}", company.Token, Order(company, 160m), version)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var other = await CustomerAsync(company.Token, "CLI-2", "t");
        (await ProblemCodeAsync(await SendAsync(HttpMethod.Put, $"/api/v1/sales/orders/{id}", company.Token, Order(company with { Customer = other }, 150m))))
            .Should().Be("sales.order_parties_fixed");

        var fulfilled = await Json(await SendAsync(HttpMethod.Post, $"/api/v1/sales/orders/{id}/fulfil", company.Token));
        fulfilled.GetProperty("status").GetString().Should().Be("fulfilled");
        (await ProblemCodeAsync(await SendAsync(HttpMethod.Put, $"/api/v1/sales/orders/{id}", company.Token, Order(company, 170m)))).Should().Be("sales.order_closed");
        (await ProblemCodeAsync(await SendAsync(HttpMethod.Post, $"/api/v1/sales/orders/{id}/cancel", company.Token, new { reason = "Chantier arrêté" })))
            .Should().Be("sales.order_closed");
        (await LedgerAsync(company.Tenant)).Should().EndWith("sales.order_created.v1,sales.order_changed.v1,sales.order_closed.v1");
    }

    [Fact]
    public async Task A_cancelled_order_keeps_its_reason()
    {
        var company = await CompanyAsync(basis: "t");
        var id = (await Json(await SendAsync(HttpMethod.Post, "/api/v1/sales/orders", company.Token, Order(company, 40m)))).GetProperty("id").GetGuid();

        (await ProblemCodeAsync(await SendAsync(HttpMethod.Post, $"/api/v1/sales/orders/{id}/cancel", company.Token, new { reason = "  " })))
            .Should().Be("sales.order_reason_invalid");
        var cancelled = await Json(await SendAsync(HttpMethod.Post, $"/api/v1/sales/orders/{id}/cancel", company.Token, new { reason = " Chantier arrêté " }));

        cancelled.GetProperty("status").GetString().Should().Be("cancelled");
        cancelled.GetProperty("cancelReason").GetString().Should().Be("Chantier arrêté");
    }

    [Fact]
    public async Task An_order_names_a_customer_who_loads_at_the_site_an_active_product_and_a_window()
    {
        var company = await CompanyAsync(basis: "t");
        var elsewhere = await SiteAsync(company.Token, "SUD");
        var onlyNord = await CustomerAsync(company.Token, "CLI-NORD", "t", company.Site);

        async Task<string?> Refused(object body) => await ProblemCodeAsync(await SendAsync(HttpMethod.Post, "/api/v1/sales/orders", company.Token, body));

        (await Refused(Order(company with { Site = elsewhere, Customer = onlyNord }, 10m))).Should().Be("sales.order_customer_unknown");
        (await Refused(Order(company with { Product = Guid.NewGuid() }, 10m))).Should().Be("sales.order_product_unknown");
        (await Refused(Order(company with { Site = Guid.NewGuid() }, 10m))).Should().Be("sales.order_site_unknown");
        (await Refused(Order(company, 0.0001m))).Should().Be("sales.order_quantity_invalid");
        (await Refused(new { customerId = company.Customer, siteId = company.Site, productId = company.Product, quantity = 5m, deliverFrom = Day(3), deliverTo = Day(2) }))
            .Should().Be("sales.order_window_invalid");
        (await Refused(new { customerId = company.Customer, siteId = company.Site })).Should().Be("sales.order_incomplete");
        (await Refused(Order(company with { Customer = Guid.NewGuid() }, 10m))).Should().Be("sales.order_customer_unknown");
    }

    [Fact]
    public async Task The_weighmaster_reads_orders_and_does_not_write_them()
    {
        var company = await CompanyAsync(basis: "t");
        var weighmaster = TestTokens.ForTenant(company.Tenant, SalesHost.Weighmaster);

        (await SendAsync(HttpMethod.Get, "/api/v1/sales/orders", weighmaster)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Post, "/api/v1/sales/orders", weighmaster, Order(company, 10m))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Put, "/api/v1/sales/settings/order-tolerance", weighmaster, new { orderTolerancePercent = 5m }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Another_company_s_order_is_not_found()
    {
        var company = await CompanyAsync(basis: "t");
        var id = (await Json(await SendAsync(HttpMethod.Post, "/api/v1/sales/orders", company.Token, Order(company, 10m)))).GetProperty("id").GetGuid();
        var stranger = await CompanyAsync(basis: "t");

        (await SendAsync(HttpMethod.Get, $"/api/v1/sales/orders/{id}", stranger.Token)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Post, $"/api/v1/sales/orders/{id}/fulfil", stranger.Token)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Items(await SendAsync(HttpMethod.Get, "/api/v1/sales/orders", stranger.Token))).Should().BeEmpty();
    }

    private sealed record Company(Guid Tenant, string Token, Guid Site, Guid Customer, Guid Product);

    private async Task<Company> CompanyAsync(string basis)
    {
        var slug = $"o-{Guid.NewGuid():N}"[..20];
        var response = await SendAsync(HttpMethod.Post, "/api/v1/tenancy/tenants", TestTokens.ForPlatformOperator(), new { slug, name = $"Carrière {slug}" });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var tenant = (await Json(response)).GetProperty("id").GetGuid();
        var token = TestTokens.ForTenant(tenant);
        var site = await SiteAsync(token, "NORD");
        var customer = await CustomerAsync(token, "CLI-1", basis);
        return new Company(tenant, token, site, customer, await ProductAsync(token));
    }

    private async Task<Guid> ProductAsync(string token)
    {
        var material = await SendAsync(HttpMethod.Post, "/api/v1/materials", token, new
        {
            code = "MAT-816",
            name = "Gravier 8/16",
            kind = "product",
            densities = new { loose = 1.50m, compacted = 1.75m, moisture = 0.02m },
            effectiveFrom = Day(-30),
        });
        material.StatusCode.Should().Be(HttpStatusCode.Created);
        var product = await SendAsync(HttpMethod.Post, "/api/v1/sales/products", token,
            new { code = "G-8/16", name = "Gravier 8/16", materialId = (await Json(material)).GetProperty("id").GetGuid(), saleUnit = "t" });
        product.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(product)).GetProperty("id").GetGuid();
    }

    private async Task<Guid> CustomerAsync(string token, string code, string basis, params Guid[] allowedSiteIds)
    {
        var response = await SendAsync(HttpMethod.Post, "/api/v1/sales/customers", token, new { code, legalName = $"Client {code}", basis, allowedSiteIds });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private async Task<Guid> SiteAsync(string token, string code)
    {
        var response = await SendAsync(HttpMethod.Post, "/api/v1/organization/sites", token, new
        {
            code,
            name = $"Carrière {code}",
            type = "quarry",
            address = new { line = "Route de Bizerte km 12", city = "Tunis", region = (string?)null, postalCode = "1000", country = "TN" },
            location = new { latitude = 36.8045, longitude = 10.0056 },
            boundary = (object?)null,
            timeZone = "Africa/Tunis",
            currency = (string?)null,
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private async Task<string> LedgerAsync(Guid tenant)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"SELECT string_agg(event_type, ',' ORDER BY seq) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type LIKE 'sales.order%'", connection);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, object? body = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (method != HttpMethod.Get)
        {
            request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage response) =>
        (await Json(response)).TryGetProperty("code", out var code) ? code.GetString() : $"{(int)response.StatusCode} without code";

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    private static async Task<IReadOnlyList<JsonElement>> Items(HttpResponseMessage response) =>
        [.. (await Json(response)).GetProperty("items").EnumerateArray()];
}
