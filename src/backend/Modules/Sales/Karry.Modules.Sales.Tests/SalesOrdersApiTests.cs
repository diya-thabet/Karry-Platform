using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Weighbridge.Contracts;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Sales.Tests;

/// <summary>
/// Sales orders over HTTP (US-P3-SAL-03, ADR-0051 §5): written in the customer's unit, changed while open, fulfilled or
/// cancelled by a person; progress is what the weighbridge's counted tickets delivered, warned past the tolerance.
/// </summary>
[Trait("Story", "US-P3-SAL-03")]
public sealed class SalesOrdersApiTests(SalesHost host) : IClassFixture<SalesHost>
{
    private const string Orders = "/api/v1/sales/orders";
    private const string Tolerance = "/api/v1/sales/settings/order-tolerance";

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static OrderBody Order(Company company) => new()
    {
        CustomerId = company.Customer,
        SiteId = company.Site,
        ProductId = company.Product,
        Quantity = 100m,
        DeliverFrom = Today,
        DeliverTo = Today.AddDays(14),
    };

    [Fact]
    public async Task An_order_is_written_in_the_customer_s_unit_listed_by_site_and_status_and_ledgered()
    {
        var company = await CompanyAsync("m3-loose");

        var created = await SendAsync(company, new Call(HttpMethod.Post, Orders) { Body = Order(company) with { Quantity = 120.5m, Reference = " BC-2026-118 " } });

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var order = await Json(created);
        order.GetProperty("unit").GetString().Should().Be("m3-loose");
        order.GetProperty("quantity").GetDecimal().Should().Be(120.5m);
        order.GetProperty("reference").GetString().Should().Be("BC-2026-118");
        order.GetProperty("status").GetString().Should().Be("open");
        order.GetProperty("delivered").GetDecimal().Should().Be(0m);
        var open = await Items(await SendAsync(company, new Call(HttpMethod.Get, $"{Orders}?siteId={company.Site}&status=open")));
        open.Select(o => o.GetProperty("id").GetGuid()).Should().Equal(order.GetProperty("id").GetGuid());
        (await Items(await SendAsync(company, new Call(HttpMethod.Get, $"{Orders}?status=fulfilled")))).Should().BeEmpty();
        (await SendAsync(company, new Call(HttpMethod.Get, $"{Orders}?status=late"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await LedgerAsync(company)).Should().EndWith("sales.order_created.v1");
    }

    [Fact]
    [Trait("TestCase", "TC-P3-SAL-005")]
    public async Task Progress_is_what_the_counted_tickets_delivered_and_warns_past_the_company_s_tolerance()
    {
        var company = await CompanyAsync("t");
        var id = await CreatedAsync(company, Order(company));
        var read = new Call(HttpMethod.Get, $"{Orders}/{id}");

        host.Progress.Set(id, new OrderDelivered(Tickets: 4, Tonnes: 108m, CubicMetresLoose: 72m));
        var within = await Json(await SendAsync(company, read));
        within.GetProperty("status").GetString().Should().Be("in_progress");
        within.GetProperty("delivered").GetDecimal().Should().Be(108m);
        within.GetProperty("tickets").GetInt32().Should().Be(4);
        within.GetProperty("overTolerance").GetBoolean().Should().BeFalse();

        host.Progress.Set(id, new OrderDelivered(Tickets: 5, Tonnes: 110.001m, CubicMetresLoose: 0m));
        (await Json(await SendAsync(company, read))).GetProperty("overTolerance").GetBoolean().Should().BeTrue();

        (await SendAsync(company, new Call(HttpMethod.Put, Tolerance) { Body = new { orderTolerancePercent = 12.5m } })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(await SendAsync(company, read))).GetProperty("overTolerance").GetBoolean().Should().BeFalse();
        (await Json(await SendAsync(company, new Call(HttpMethod.Get, "/api/v1/sales/settings")))).GetProperty("orderTolerancePercent").GetDecimal().Should().Be(12.5m);
        (await ProblemCodeAsync(await SendAsync(company, new Call(HttpMethod.Put, Tolerance) { Body = new { orderTolerancePercent = 100.5m } })))
            .Should().Be("sales.order_tolerance_invalid");
        (await LedgerAsync(company)).Should().EndWith("sales.order_created.v1,sales.order_tolerance_set.v1");
    }

    [Fact]
    public async Task An_open_order_changes_on_the_version_read_and_a_fulfilled_one_no_longer_changes()
    {
        var company = await CompanyAsync("t");
        var created = await Json(await SendAsync(company, new Call(HttpMethod.Post, Orders) { Body = Order(company) }));
        var put = new Call(HttpMethod.Put, $"{Orders}/{created.GetProperty("id").GetGuid()}") { IfMatch = created.GetProperty("version").GetString() };

        var changed = await SendAsync(company, put with { Body = Order(company) with { Quantity = 150m } });
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(changed)).GetProperty("quantity").GetDecimal().Should().Be(150m);
        (await SendAsync(company, put with { Body = Order(company) with { Quantity = 160m } })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var other = await CustomerAsync(company, new CustomerBody { Code = "CLI-2" });
        var unversioned = put with { IfMatch = null };
        (await ProblemCodeAsync(await SendAsync(company, unversioned with { Body = Order(company) with { CustomerId = other } }))).Should().Be("sales.order_parties_fixed");

        var fulfilled = await Json(await SendAsync(company, new Call(HttpMethod.Post, $"{put.Path}/fulfil")));
        fulfilled.GetProperty("status").GetString().Should().Be("fulfilled");
        (await ProblemCodeAsync(await SendAsync(company, unversioned with { Body = Order(company) with { Quantity = 170m } }))).Should().Be("sales.order_closed");
        (await ProblemCodeAsync(await SendAsync(company, new Call(HttpMethod.Post, $"{put.Path}/cancel") { Body = new { reason = "Chantier arrêté" } })))
            .Should().Be("sales.order_closed");
        (await LedgerAsync(company)).Should().EndWith("sales.order_created.v1,sales.order_changed.v1,sales.order_closed.v1");
    }

    [Fact]
    public async Task A_cancelled_order_keeps_its_reason()
    {
        var company = await CompanyAsync("t");
        var cancel = new Call(HttpMethod.Post, $"{Orders}/{await CreatedAsync(company, Order(company))}/cancel");

        (await ProblemCodeAsync(await SendAsync(company, cancel with { Body = new { reason = "  " } }))).Should().Be("sales.order_reason_invalid");
        var cancelled = await Json(await SendAsync(company, cancel with { Body = new { reason = " Chantier arrêté " } }));

        cancelled.GetProperty("status").GetString().Should().Be("cancelled");
        cancelled.GetProperty("cancelReason").GetString().Should().Be("Chantier arrêté");
    }

    [Fact]
    public async Task An_order_names_a_customer_who_loads_at_the_site_an_active_product_and_a_window()
    {
        var company = await CompanyAsync("t");
        var elsewhere = await SiteAsync(company, "SUD");
        var onlyNord = await CustomerAsync(company, new CustomerBody { Code = "CLI-NORD", AllowedSiteIds = [company.Site] });
        var order = Order(company);

        async Task<string?> Refused(object body) => await ProblemCodeAsync(await SendAsync(company, new Call(HttpMethod.Post, Orders) { Body = body }));

        (await Refused(order with { SiteId = elsewhere, CustomerId = onlyNord })).Should().Be("sales.order_customer_unknown");
        (await Refused(order with { CustomerId = Guid.NewGuid() })).Should().Be("sales.order_customer_unknown");
        (await Refused(order with { ProductId = Guid.NewGuid() })).Should().Be("sales.order_product_unknown");
        (await Refused(order with { SiteId = Guid.NewGuid() })).Should().Be("sales.order_site_unknown");
        (await Refused(order with { Quantity = 0.0001m })).Should().Be("sales.order_quantity_invalid");
        (await Refused(order with { DeliverFrom = Today.AddDays(3), DeliverTo = Today.AddDays(2) })).Should().Be("sales.order_window_invalid");
        (await Refused(order with { ProductId = null })).Should().Be("sales.order_incomplete");
    }

    [Fact]
    public async Task The_weighmaster_reads_orders_and_does_not_write_them()
    {
        var company = await CompanyAsync("t");
        var weighmaster = company with { Token = TestTokens.ForTenant(company.Tenant, SalesHost.Weighmaster) };

        (await SendAsync(weighmaster, new Call(HttpMethod.Get, Orders))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(weighmaster, new Call(HttpMethod.Post, Orders) { Body = Order(company) })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(weighmaster, new Call(HttpMethod.Put, Tolerance) { Body = new { orderTolerancePercent = 5m } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Another_company_s_order_is_not_found()
    {
        var company = await CompanyAsync("t");
        var path = $"{Orders}/{await CreatedAsync(company, Order(company))}";
        var stranger = await CompanyAsync("t");

        (await SendAsync(stranger, new Call(HttpMethod.Get, path))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(stranger, new Call(HttpMethod.Post, $"{path}/fulfil"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Items(await SendAsync(stranger, new Call(HttpMethod.Get, Orders)))).Should().BeEmpty();
    }

    [Fact]
    [Trait("TestCase", "TC-P3-SAL-005")]
    public async Task A_weighbridge_desk_downloads_its_site_s_open_orders_with_their_progress_and_limit()
    {
        var company = await CompanyAsync("t");
        var open = await CreatedAsync(company, Order(company) with { Reference = "BC-1" });
        var done = await CreatedAsync(company, Order(company));
        (await SendAsync(company, new Call(HttpMethod.Post, $"{Orders}/{done}/fulfil"))).StatusCode.Should().Be(HttpStatusCode.OK);
        var elsewhere = await SiteAsync(company, "SUD");
        await CreatedAsync(company, Order(company) with { SiteId = elsewhere });
        host.Progress.Set(open, new OrderDelivered(Tickets: 2, Tonnes: 52.96m, CubicMetresLoose: 0m));

        var desk = await DeskOrdersAsync(company, new BuildingBlocks.Sync.SyncScope(Guid.NewGuid(), company.Site) { Role = "weighbridge" });
        var field = await DeskOrdersAsync(company, new BuildingBlocks.Sync.SyncScope(Guid.NewGuid(), company.Site));

        var delta = desk.Single();
        (delta.Name, delta.Replace).Should().Be(("orders", true), "progress changes with tickets, so the desk gets them whole");
        var row = delta.Upserts.Cast<Infrastructure.OrderSyncRow>().Single();
        (row.Id, row.Reference, row.Unit, row.Delivered, row.Limit).Should().Be((open, "BC-1", "t", 52.96m, 110m));
        field.Should().BeEmpty("a field tablet takes no orders");
    }

    private async Task<IReadOnlyList<BuildingBlocks.Sync.SyncDelta>> DeskOrdersAsync(Company company, BuildingBlocks.Sync.SyncScope scope)
    {
        await using var services = host.Services.CreateAsyncScope();
        services.ServiceProvider.GetRequiredService<BuildingBlocks.Tenancy.ITenantContext>().Set(new SharedKernel.Tenancy.TenantId(company.Tenant));
        var source = services.ServiceProvider.GetServices<BuildingBlocks.Sync.ISyncSource>().Single(s => s.GetType().Name == "DeskOrdersSync");
        return await source.ChangesAsync(scope, null, Ct);
    }

    /// <summary>A company of the test: its token, a site, a customer and a product.</summary>
    private sealed record Company
    {
        public required Guid Tenant { get; init; }

        public required string Token { get; init; }

        public Guid Site { get; init; }

        public Guid Customer { get; init; }

        public Guid Product { get; init; }
    }

    /// <summary>An order as the API takes it.</summary>
    private sealed record OrderBody
    {
        public Guid? CustomerId { get; init; }

        public Guid? SiteId { get; init; }

        public Guid? ProductId { get; init; }

        public decimal Quantity { get; init; }

        public DateOnly DeliverFrom { get; init; }

        public DateOnly DeliverTo { get; init; }

        public string? Reference { get; init; }
    }

    private sealed record CustomerBody
    {
        public required string Code { get; init; }

        public string Basis { get; init; } = "t";

        public Guid[] AllowedSiteIds { get; init; } = [];
    }

    /// <summary>One request: the method, the path, a body, and the version read (<c>If-Match</c>).</summary>
    private sealed record Call(HttpMethod Method, string Path)
    {
        public object? Body { get; init; }

        public string? IfMatch { get; init; }
    }

    private async Task<Company> CompanyAsync(string basis)
    {
        var slug = $"o-{Guid.NewGuid():N}"[..20];
        var operators = new Company { Tenant = Guid.Empty, Token = TestTokens.ForPlatformOperator() };
        var tenant = await CreatedAsync(operators, new Call(HttpMethod.Post, "/api/v1/tenancy/tenants") { Body = new { slug, name = $"Carrière {slug}" } });
        var company = new Company { Tenant = tenant, Token = TestTokens.ForTenant(tenant) };
        company = company with { Site = await SiteAsync(company, "NORD") };
        company = company with { Customer = await CustomerAsync(company, new CustomerBody { Code = "CLI-1", Basis = basis }) };
        return company with { Product = await ProductAsync(company) };
    }

    private async Task<Guid> ProductAsync(Company company)
    {
        var material = await CreatedAsync(company, new Call(HttpMethod.Post, "/api/v1/materials")
        {
            Body = new
            {
                code = "MAT-816",
                name = "Gravier 8/16",
                kind = "product",
                densities = new { loose = 1.50m, compacted = 1.75m, moisture = 0.02m },
                effectiveFrom = Today.AddDays(-30),
            },
        });
        return await CreatedAsync(company, new Call(HttpMethod.Post, "/api/v1/sales/products")
        {
            Body = new { code = "G-8/16", name = "Gravier 8/16", materialId = material, saleUnit = "t" },
        });
    }

    private Task<Guid> CustomerAsync(Company company, CustomerBody customer) =>
        CreatedAsync(company, new Call(HttpMethod.Post, "/api/v1/sales/customers")
        {
            Body = new { code = customer.Code, legalName = $"Client {customer.Code}", basis = customer.Basis, allowedSiteIds = customer.AllowedSiteIds },
        });

    private Task<Guid> SiteAsync(Company company, string code) =>
        CreatedAsync(company, new Call(HttpMethod.Post, "/api/v1/organization/sites")
        {
            Body = new
            {
                code,
                name = $"Carrière {code}",
                type = "quarry",
                address = new { line = "Route de Bizerte km 12", city = "Tunis", region = (string?)null, postalCode = "1000", country = "TN" },
                location = new { latitude = 36.8045, longitude = 10.0056 },
                boundary = (object?)null,
                timeZone = "Africa/Tunis",
                currency = (string?)null,
            },
        });

    private Task<Guid> CreatedAsync(Company company, OrderBody order) => CreatedAsync(company, new Call(HttpMethod.Post, Orders) { Body = order });

    /// <summary>The ID of what <paramref name="call"/> created.</summary>
    private async Task<Guid> CreatedAsync(Company company, Call call)
    {
        var response = await SendAsync(company, call);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private async Task<string> LedgerAsync(Company company)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT string_agg(event_type, ',' ORDER BY seq) FROM audit.ledger_entries WHERE tenant_id = $1 AND event_type LIKE 'sales.order%'", connection);
        command.Parameters.AddWithValue(company.Tenant);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    private async Task<HttpResponseMessage> SendAsync(Company who, Call call)
    {
        using var request = new HttpRequestMessage(call.Method, call.Path);
        if (call.IfMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", call.IfMatch);
        }

        if (call.Body is not null)
        {
            request.Content = JsonContent.Create(call.Body);
        }

        if (call.Method != HttpMethod.Get)
        {
            request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", who.Token);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage response) =>
        (await Json(response)).TryGetProperty("code", out var code) ? code.GetString() : $"{(int)response.StatusCode} without code";

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    private static async Task<IReadOnlyList<JsonElement>> Items(HttpResponseMessage response) =>
        [.. (await Json(response)).GetProperty("items").EnumerateArray()];
}
