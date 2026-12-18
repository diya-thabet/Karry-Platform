using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Testing;

namespace Karry.Modules.Inventory.Tests;

/// <summary>US-P5-INV-03: what a store held at the start is submitted by one person and posted when another approves (ADR-0057 §12).</summary>
[Trait("Story", "US-P5-INV-03")]
public sealed class StockOpeningApiTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private const string Api = "/api/v1/inventory";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Company(Guid Id)
    {
        public string As(string subject) => TestTokens.ForTenant(Id, subject);
    }

    private sealed record World(Company Company, Guid Site, Guid Store, Guid Item);

    private sealed record Decision(string Action, string By)
    {
        public object Body { get; init; } = new { };
    }

    [Fact]
    public async Task Nothing_is_in_stock_until_a_second_person_approves()
    {
        var world = await WorldAsync();
        var opening = await SubmitAsync(world, "user-1");

        (await HeldAsync(world)).GetArrayLength().Should().Be(0, "a submitted opening balance moves no stock");
        var approved = await DecideAsync(world, opening, new Decision("approve", "admin-2"));

        approved.StatusCode.Should().Be(HttpStatusCode.OK);
        var held = (await HeldAsync(world))[0];
        (held.GetProperty("quantity").GetDecimal(), held.GetProperty("value").GetDecimal()).Should().Be((10m, 50m));
        (await Json(approved)).GetProperty("receiptId").GetGuid().Should().NotBeEmpty();
    }

    [Fact]
    public async Task Whoever_submitted_it_does_not_approve_it_whatever_their_role()
    {
        var world = await WorldAsync();
        var opening = await SubmitAsync(world, "user-1");

        await RefusedAsync(world, opening, new Decision("approve", "user-1"), (HttpStatusCode.Forbidden, "inventory.opening_same_person"));
    }

    [Fact]
    public async Task A_storekeeper_submits_and_finance_approves_but_the_storekeeper_cannot_approve()
    {
        var world = await WorldAsync();
        host.SiteOf[InventoryHost.Storekeeper] = world.Site;
        var opening = await SubmitAsync(world, InventoryHost.Storekeeper);

        (await DecideAsync(world, opening, new Decision("approve", InventoryHost.Storekeeper))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await DecideAsync(world, opening, new Decision("approve", InventoryHost.Finance))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await HeldAsync(world))[0].GetProperty("quantity").GetDecimal().Should().Be(10m);
    }

    [Fact]
    public async Task One_opening_balance_waits_per_store_and_a_decided_one_is_final()
    {
        var world = await WorldAsync();
        var first = await SubmitAsync(world, "user-1");

        var second = await SendAsync(HttpMethod.Post, $"{Api}/warehouses/{world.Store}/openings", world.Company.As("user-1"), Lines(world));
        var rejected = await DecideAsync(world, first, new Decision("reject", "admin-2") { Body = new { reason = "Counted twice" } });
        var again = await DecideAsync(world, first, new Decision("approve", "admin-2"));

        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        rejected.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(rejected)).GetProperty("reason").GetString().Should().Be("Counted twice");
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await HeldAsync(world)).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task An_item_that_has_stock_by_approval_time_is_refused()
    {
        var world = await WorldAsync();
        var opening = await SubmitAsync(world, "user-1");
        await SendAsync(HttpMethod.Post, $"{Api}/warehouses/{world.Store}/receipts", world.Company.As("user-1"), new
        {
            supplier = "Comptoir",
            reference = "BL-1",
            receivedOn = "2026-12-01",
            lines = new[] { new { itemId = world.Item, quantity = 1, unitPrice = 5 } },
        });

        var approved = await DecideAsync(world, opening, new Decision("approve", "admin-2"));

        approved.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(approved)).GetProperty("code").GetString().Should().Be("inventory.opening_store_has_stock");
    }

    [Fact]
    public async Task A_storekeeper_of_the_stores_site_sees_what_the_opening_balance_cost()
    {
        var world = await WorldAsync();
        host.SiteOf[InventoryHost.Storekeeper] = world.Site;

        var opening = await SubmitAsync(world, InventoryHost.Storekeeper);

        opening.GetProperty("total").GetDecimal().Should().Be(50m);
        opening.GetProperty("lines")[0].GetProperty("unitPrice").GetDecimal().Should().Be(5m);
    }

    [Fact]
    public async Task An_item_that_changed_since_the_submission_is_not_posted()
    {
        var world = await WorldAsync();
        var opening = await SubmitAsync(world, "user-1");
        await FollowByLotAsync(world);

        await RefusedAsync(world, opening, new Decision("approve", "admin-2"), (HttpStatusCode.Conflict, "inventory.opening_changed"));
    }

    [Fact]
    public async Task An_archived_store_takes_no_approval_but_still_a_rejection()
    {
        var world = await WorldAsync();
        var opening = await SubmitAsync(world, "user-1");
        await SendAsync(HttpMethod.Post, $"{Api}/warehouses/{world.Store}/archive", world.Company.As("user-1"));

        var approved = await DecideAsync(world, opening, new Decision("approve", "admin-2"));
        var rejected = await DecideAsync(world, opening, new Decision("reject", "admin-2") { Body = new { reason = "Store closed" } });

        (approved.StatusCode, rejected.StatusCode).Should().Be((HttpStatusCode.Conflict, HttpStatusCode.OK));
        (await Json(approved)).GetProperty("code").GetString().Should().Be("inventory.warehouse_archived");
    }

    /// <summary>The decision is refused with this answer, and nothing is in stock.</summary>
    private async Task RefusedAsync(World world, JsonElement opening, Decision decision, (HttpStatusCode Status, string Code) expected)
    {
        var response = await DecideAsync(world, opening, decision);

        response.StatusCode.Should().Be(expected.Status);
        (await Json(response)).GetProperty("code").GetString().Should().Be(expected.Code);
        (await HeldAsync(world)).GetArrayLength().Should().Be(0);
    }

    /// <summary>The item is followed by lot from now on; it has had no stock, so this is allowed.</summary>
    private async Task FollowByLotAsync(World world)
    {
        var token = world.Company.As("user-1");
        var read = await SendAsync(HttpMethod.Get, $"{Api}/items/{world.Item}", token);
        using var change = new HttpRequestMessage(HttpMethod.Put, new Uri($"{Api}/items/{world.Item}", UriKind.Relative))
        {
            Content = JsonContent.Create(new { code = "HUILE", name = "Huile", category = "lubricant", unit = "l", tracking = "lot" }),
        };
        change.Headers.IfMatch.Add(read.Headers.ETag!);
        change.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        change.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await host.Client.SendAsync(change, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static object Lines(World world) => new { lines = new[] { new { itemId = world.Item, quantity = 10, unitPrice = 5 } } };

    private async Task<JsonElement> SubmitAsync(World world, string subject)
    {
        var response = await SendAsync(HttpMethod.Post, $"{Api}/warehouses/{world.Store}/openings", world.Company.As(subject), Lines(world));
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return await Json(response);
    }

    private Task<HttpResponseMessage> DecideAsync(World world, JsonElement opening, Decision decision) =>
        SendAsync(HttpMethod.Post, $"{Api}/warehouses/{world.Store}/openings/{opening.GetProperty("id").GetGuid()}/{decision.Action}", world.Company.As(decision.By), decision.Body);

    private async Task<JsonElement> HeldAsync(World world)
    {
        var response = await SendAsync(HttpMethod.Get, $"{Api}/warehouses/{world.Store}/stock", world.Company.As("user-1"));
        return (await Json(response)).GetProperty("items");
    }

    private async Task<World> WorldAsync()
    {
        var slug = $"t-{Guid.NewGuid():N}"[..20];
        var platform = TestTokens.ForPlatformOperator();
        var company = new Company(await CreatedAsync("/api/v1/tenancy/tenants", platform, new { slug, name = $"Carrière {slug}" }));
        var site = host.Sites.Add();
        var admin = company.As("user-1");
        var store = await CreatedAsync($"{Api}/warehouses", admin, new { siteId = site, name = "Magasin", kind = "site" });
        var item = await CreatedAsync($"{Api}/items", admin, new { code = "HUILE", name = "Huile", category = "lubricant", unit = "l", tracking = "none" });
        return new(company, site, store, item);
    }

    private async Task<Guid> CreatedAsync(string path, string token, object body)
    {
        var response = await SendAsync(HttpMethod.Post, path, token, body);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        if (method != HttpMethod.Get)
        {
            request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
}
