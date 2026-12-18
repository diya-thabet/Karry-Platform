using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Testing;

namespace Karry.Modules.Inventory.Tests;

/// <summary>US-P5-INV-04 and 08: lots and serial numbers received and found (ADR-0057 §11).</summary>
[Trait("Story", "US-P5-INV-08")]
public sealed class StockBatchApiTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private const string Api = "/api/v1/inventory";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Pair = ["inj-1", "INJ-2"];

    private static readonly string[] Again = ["Inj-1"];

    private sealed record Company(string Token);

    private sealed record World(Company Company, Guid Store, Guid Grease, Guid Injector);

    [Fact]
    public async Task A_lot_adds_up_over_receipts()
    {
        var world = await WorldAsync();

        await ReceiveAsync(world, new { itemId = world.Grease, quantity = 3, unitPrice = 2, lot = "l-7" });
        await ReceiveAsync(world, new { itemId = world.Grease, quantity = 2, unitPrice = 2, lot = "L-7" });

        var held = (await GetAsync(world, At($"{Api}/warehouses/{world.Store}/stock")))[0];
        held.GetProperty("quantity").GetDecimal().Should().Be(5m);
        var lot = held.GetProperty("lots").EnumerateArray().Should().ContainSingle().Which;
        (lot.GetProperty("lot").GetString(), lot.GetProperty("quantity").GetDecimal()).Should().Be(("L-7", 5m));
    }

    [Fact]
    public async Task Each_serial_is_found_in_its_store_and_is_in_stock_once()
    {
        var world = await WorldAsync();

        var received = await ReceiveAsync(world, new { itemId = world.Injector, quantity = 2, unitPrice = 450, serials = Pair });
        var again = await ReceiveAsync(world, new { itemId = world.Injector, quantity = 1, unitPrice = 450, serials = Again });

        received.StatusCode.Should().Be(HttpStatusCode.Created);
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(again)).GetProperty("code").GetString().Should().Be("inventory.receipt_serial_held");
        var found = (await GetAsync(world, At($"{Api}/items/{world.Injector}/serials?number=inj-1"))).EnumerateArray().Should().ContainSingle().Which;
        found.GetProperty("warehouseId").GetGuid().Should().Be(world.Store);
        (await GetAsync(world, At($"{Api}/items/{world.Injector}/serials"))).GetArrayLength().Should().Be(2);
        (await GetAsync(world, At($"{Api}/warehouses/{world.Store}/stock")))[0].GetProperty("value").GetDecimal().Should().Be(900m, "nothing of the refused receipt is kept");
    }

    private Task<HttpResponseMessage> ReceiveAsync(World world, object line) =>
        SendAsync(HttpMethod.Post, At($"{Api}/warehouses/{world.Store}/receipts"), world.Company,
            new { supplier = "Comptoir", reference = "BL-9", receivedOn = "2026-12-01", lines = new[] { line } });

    private async Task<JsonElement> GetAsync(World world, Uri path)
    {
        var response = await SendAsync(HttpMethod.Get, path, world.Company);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await Json(response)).GetProperty("items");
    }

    private async Task<World> WorldAsync()
    {
        var slug = $"t-{Guid.NewGuid():N}"[..20];
        var platform = new Company(TestTokens.ForPlatformOperator());
        var id = await CreatedAsync(At("/api/v1/tenancy/tenants"), platform, new { slug, name = $"Carrière {slug}" });
        var company = new Company(TestTokens.ForTenant(id));
        var store = await CreatedAsync(At($"{Api}/warehouses"), company, new { siteId = host.Sites.Add(), name = "Magasin", kind = "site" });
        var grease = await CreatedAsync(At($"{Api}/items"), company, new { code = "GRAISSE", name = "Graisse", category = "lubricant", unit = "kg", tracking = "lot" });
        var injector = await CreatedAsync(At($"{Api}/items"), company, new { code = "INJ", name = "Injecteur", category = "spare-part", unit = "pcs", tracking = "serial" });
        return new(company, store, grease, injector);
    }

    private async Task<Guid> CreatedAsync(Uri path, Company company, object body)
    {
        var response = await SendAsync(HttpMethod.Post, path, company, body);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri path, Company company, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (method != HttpMethod.Get)
        {
            request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", company.Token);
        return await host.Client.SendAsync(request, Ct);
    }

    private static Uri At(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
}
