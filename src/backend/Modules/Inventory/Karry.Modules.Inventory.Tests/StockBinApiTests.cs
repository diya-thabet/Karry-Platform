using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Testing;

namespace Karry.Modules.Inventory.Tests;

/// <summary>US-P5-INV-01 AC3: bins in a store, and where stock is put (ADR-0057 §13).</summary>
[Trait("Story", "US-P5-INV-01")]
public sealed class StockBinApiTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private const string Api = "/api/v1/inventory";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Company(string Token);

    private sealed record World(Company Company, Guid Store, Guid Other, Guid Item);

    [Fact]
    public async Task A_store_without_bins_takes_none_and_a_store_with_bins_needs_one_on_every_line()
    {
        var world = await WorldAsync();
        var bin = await AddBinAsync(world, world.Store, "a-01");

        var needs = await ReceiveAsync(world, world.Store, null);
        var elsewhere = await ReceiveAsync(world, world.Other, bin);
        var placed = await ReceiveAsync(world, world.Store, bin);

        (needs.StatusCode, elsewhere.StatusCode, placed.StatusCode).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.Created));
        (await Json(needs)).GetProperty("code").GetString().Should().Be("inventory.bin_required");
        (await Json(elsewhere)).GetProperty("code").GetString().Should().Be("inventory.bin_unknown");
    }

    [Fact]
    public async Task A_store_that_has_bins_does_not_take_the_bin_of_another_store()
    {
        var world = await WorldAsync();
        var mine = await AddBinAsync(world, world.Store, "C-03");
        await AddBinAsync(world, world.Other, "C-03");

        var theirs = await ReceiveAsync(world, world.Other, mine);

        theirs.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(theirs)).GetProperty("code").GetString().Should().Be("inventory.bin_unknown");
    }

    [Fact]
    public async Task Stock_says_where_it_is_and_a_bin_that_holds_stock_is_not_archived()
    {
        var world = await WorldAsync();
        var bin = await AddBinAsync(world, world.Store, "A-01");
        await ReceiveAsync(world, world.Store, bin);
        await ReceiveAsync(world, world.Store, bin);

        var held = (await GetAsync(world, $"{Api}/warehouses/{world.Store}/stock")).GetProperty("items")[0];
        var archived = await SendAsync(HttpMethod.Post, $"{Api}/warehouses/{world.Store}/bins/{bin}/archive", world.Company);

        var placed = held.GetProperty("placed").EnumerateArray().Should().ContainSingle().Which;
        (placed.GetProperty("bin").GetString(), placed.GetProperty("quantity").GetDecimal()).Should().Be(("A-01", 6m));
        archived.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(archived)).GetProperty("code").GetString().Should().Be("inventory.bin_holds_stock");
    }

    [Fact]
    public async Task A_code_is_taken_once_in_a_store_and_an_emptied_bin_is_archived()
    {
        var world = await WorldAsync();
        var bin = await AddBinAsync(world, world.Store, "B-02");

        var again = await SendAsync(HttpMethod.Post, $"{Api}/warehouses/{world.Store}/bins", world.Company, new { code = " b-02 " });
        var otherStore = await SendAsync(HttpMethod.Post, $"{Api}/warehouses/{world.Other}/bins", world.Company, new { code = "B-02" });
        var archived = await SendAsync(HttpMethod.Post, $"{Api}/warehouses/{world.Store}/bins/{bin}/archive", world.Company);

        (again.StatusCode, otherStore.StatusCode, archived.StatusCode).Should().Be((HttpStatusCode.Conflict, HttpStatusCode.Created, HttpStatusCode.OK));
        (await Json(archived)).GetProperty("status").GetString().Should().Be("archived");
    }

    private async Task<Guid> AddBinAsync(World world, Guid store, string code)
    {
        var response = await SendAsync(HttpMethod.Post, $"{Api}/warehouses/{store}/bins", world.Company, new { code });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> ReceiveAsync(World world, Guid store, Guid? bin) =>
        SendAsync(HttpMethod.Post, $"{Api}/warehouses/{store}/receipts", world.Company, new
        {
            supplier = "Comptoir",
            reference = "BL-9",
            receivedOn = "2026-12-01",
            lines = new[] { new { itemId = world.Item, quantity = 3, unitPrice = 2, binId = bin } },
        });

    private async Task<JsonElement> GetAsync(World world, string path)
    {
        var response = await SendAsync(HttpMethod.Get, path, world.Company);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await Json(response);
    }

    private async Task<World> WorldAsync()
    {
        var slug = $"t-{Guid.NewGuid():N}"[..20];
        var platform = new Company(TestTokens.ForPlatformOperator());
        var id = await CreatedAsync("/api/v1/tenancy/tenants", platform, new { slug, name = $"Carrière {slug}" });
        var company = new Company(TestTokens.ForTenant(id));
        var site = host.Sites.Add();
        var store = await CreatedAsync($"{Api}/warehouses", company, new { siteId = site, name = "Magasin", kind = "site" });
        var other = await CreatedAsync($"{Api}/warehouses", company, new { siteId = site, name = "Atelier", kind = "workshop" });
        var item = await CreatedAsync($"{Api}/items", company, new { code = "HUILE", name = "Huile", category = "lubricant", unit = "l", tracking = "none" });
        return new(company, store, other, item);
    }

    private async Task<Guid> CreatedAsync(string path, Company company, object body)
    {
        var response = await SendAsync(HttpMethod.Post, path, company, body);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Company company, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        if (method != HttpMethod.Get)
        {
            request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", company.Token);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
}
