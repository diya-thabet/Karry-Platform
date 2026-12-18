using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Testing;
using Npgsql;

namespace Karry.Modules.Inventory.Tests;

/// <summary>US-P5-INV-04 and 08: goods received, what a store holds and what it is worth (ADR-0057).</summary>
[Trait("Story", "US-P5-INV-08")]
public sealed class StockApiTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private const string Api = "/api/v1/inventory";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Company(Guid Id, string Token);

    /// <summary>A company with one store and one item counted in litres, bought by the drum.</summary>
    private sealed record World(Company Company, Guid Site, Guid Store, Guid Item);

    private sealed record Line(decimal Quantity, decimal UnitPrice);

    [Fact]
    public async Task What_a_store_holds_is_the_sum_of_its_entries_at_the_weighted_average()
    {
        var world = await WorldAsync();

        var first = await ReceiveAsync(world, new Line(10, 3m));
        await ReceiveAsync(world, new Line(30, 5m));

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        (await Json(first)).GetProperty("number").GetString().Should().Be("GR-2026-0001");
        var held = await HeldAsync(world);
        held.GetProperty("quantity").GetDecimal().Should().Be(40m);
        held.GetProperty("value").GetDecimal().Should().Be(180m);
        held.GetProperty("averageCost").GetDecimal().Should().Be(4.5m);
        held.GetProperty("unit").GetString().Should().Be("l");
        (await SumAsync(world.Company, "stock_entries")).Should().Be(await SumAsync(world.Company, "stock_balances")).And.Be((40m, 180m));
    }

    [Fact]
    public async Task Receipts_posted_at_once_all_count_and_are_numbered_apart()
    {
        var world = await WorldAsync();

        var posted = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => ReceiveAsync(world, new Line(1, 2m))));

        posted.Should().AllSatisfy(response => response.StatusCode.Should().Be(HttpStatusCode.Created));
        var numbers = new List<string?>();
        foreach (var response in posted)
        {
            numbers.Add((await Json(response)).GetProperty("number").GetString());
        }

        numbers.Should().OnlyHaveUniqueItems();
        (await HeldAsync(world)).GetProperty("quantity").GetDecimal().Should().Be(6m);
    }

    [Theory]
    [InlineData("stock_entries")]
    [InlineData("goods_receipts")]
    public async Task The_database_refuses_to_change_what_was_posted(string table)
    {
        var world = await WorldAsync();
        await ReceiveAsync(world, new Line(1, 2m));

        var change = () => OwnerAsync(world.Company, $"DELETE FROM inventory.{table}");

        (await change.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task An_item_that_has_had_stock_keeps_its_unit()
    {
        var world = await WorldAsync();
        await ReceiveAsync(world, new Line(1, 2m));

        var changed = await SendAsync(HttpMethod.Put, $"{Api}/items/{world.Item}", world.Company, new { code = "HUILE", name = "Huile", category = "lubricant", unit = "kg" });
        var renamed = await SendAsync(HttpMethod.Put, $"{Api}/items/{world.Item}", world.Company, new { code = "HUILE", name = "Huile 15W40", category = "lubricant", unit = "l" });

        changed.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(changed)).GetProperty("code").GetString().Should().Be("inventory.item_stocked");
        renamed.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_site_with_its_own_currency_values_its_stock_in_it_and_refuses_a_change()
    {
        var world = await WorldAsync();
        host.Sites.Currencies[world.Site] = "XOF";
        await ReceiveAsync(world, new Line(2, 1000m));

        host.Sites.Currencies[world.Site] = "EUR";
        var after = await ReceiveAsync(world, new Line(1, 1m));

        after.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(after)).GetProperty("code").GetString().Should().Be("inventory.stock_currency_changed");
        (await HeldAsync(world)).GetProperty("currency").GetString().Should().Be("XOF");
        (await SumAsync(world.Company, "stock_entries")).Should().Be((2m, 2000m), "nothing of the refused receipt is kept");
    }

    [Fact]
    public async Task A_storekeeper_receives_only_on_their_site_and_another_company_finds_nothing()
    {
        var world = await WorldAsync();
        var other = await WorldAsync();
        host.SiteOf[InventoryHost.Storekeeper] = host.Sites.Add();
        var elsewhere = new Company(world.Company.Id, TestTokens.ForTenant(world.Company.Id, InventoryHost.Storekeeper));

        var outOfReach = await ReceiveAsync(world with { Company = elsewhere }, new Line(1, 1m));
        var across = await ReceiveAsync(world with { Company = other.Company }, new Line(1, 1m));
        var theirItem = await ReceiveAsync(world with { Item = other.Item }, new Line(1, 1m));

        outOfReach.StatusCode.Should().Be(HttpStatusCode.NotFound);
        across.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Json(theirItem)).GetProperty("code").GetString().Should().Be("inventory.receipt_item_unusable");
    }

    [Fact]
    public async Task A_storekeeper_of_the_stores_site_receives_and_sees_what_it_cost()
    {
        var world = await WorldAsync();
        host.SiteOf[InventoryHost.Storekeeper] = world.Site;
        var keeper = world with { Company = new Company(world.Company.Id, TestTokens.ForTenant(world.Company.Id, InventoryHost.Storekeeper)) };

        var received = await ReceiveAsync(keeper, new Line(4, 5m));

        received.StatusCode.Should().Be(HttpStatusCode.Created);
        var receipt = await Json(received);
        receipt.GetProperty("total").GetDecimal().Should().Be(20m);
        receipt.GetProperty("lines")[0].GetProperty("unitPrice").GetDecimal().Should().Be(5m, "a line is of its receipt's site");
        receipt.GetProperty("lines")[0].GetProperty("value").GetDecimal().Should().Be(20m);
        (await HeldAsync(keeper)).GetProperty("averageCost").GetDecimal().Should().Be(5m);
    }

    private Task<HttpResponseMessage> ReceiveAsync(World world, Line line) =>
        SendAsync(HttpMethod.Post, $"{Api}/warehouses/{world.Store}/receipts", world.Company, new
        {
            supplier = "Comptoir des huiles",
            reference = "BL-114",
            receivedOn = "2026-12-01",
            lines = new[] { new { itemId = world.Item, quantity = line.Quantity, unitPrice = line.UnitPrice } },
        });

    private async Task<JsonElement> HeldAsync(World world)
    {
        var response = await SendAsync(HttpMethod.Get, $"{Api}/warehouses/{world.Store}/stock", world.Company);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await Json(response)).GetProperty("items")[0];
    }

    private async Task<World> WorldAsync()
    {
        var slug = $"t-{Guid.NewGuid():N}"[..20];
        var platform = new Company(Guid.Empty, TestTokens.ForPlatformOperator());
        var id = await CreatedAsync("/api/v1/tenancy/tenants", platform, new { slug, name = $"Carrière {slug}" });
        var company = new Company(id, TestTokens.ForTenant(id));
        var site = host.Sites.Add();
        var store = await CreatedAsync($"{Api}/warehouses", company, new { siteId = site, name = "Magasin", kind = "site" });
        var item = await CreatedAsync($"{Api}/items", company, new { code = "HUILE", name = "Huile", category = "lubricant", unit = "l" });
        return new(company, site, store, item);
    }

    private async Task<Guid> CreatedAsync(string path, Company company, object body)
    {
        var response = await SendAsync(HttpMethod.Post, path, company, body);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private async Task<(decimal Quantity, decimal Value)> SumAsync(Company company, string table)
    {
        await using var connection = new NpgsqlConnection(host.Database.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"SELECT set_config('app.tenant_id', @company, false); SELECT coalesce(sum(quantity), 0), coalesce(sum(value), 0) FROM inventory.{table} WHERE tenant_id = @company::uuid", connection);
        command.Parameters.AddWithValue("company", company.Id.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(Ct);
        await reader.NextResultAsync(Ct);
        await reader.ReadAsync(Ct);
        return (reader.GetDecimal(0), reader.GetDecimal(1));
    }

    private async Task OwnerAsync(Company company, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"SELECT set_config('app.tenant_id', @company, false); {sql}", connection);
        command.Parameters.AddWithValue("company", company.Id.ToString("D"));
        await command.ExecuteNonQueryAsync(Ct);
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
