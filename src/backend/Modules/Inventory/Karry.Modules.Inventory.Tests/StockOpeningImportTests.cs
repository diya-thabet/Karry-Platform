using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Testing;

namespace Karry.Modules.Inventory.Tests;

/// <summary>US-P5-INV-03: an opening balance from a sheet is submitted for approval, never posted (ADR-0057 §12).</summary>
[Trait("Story", "US-P5-INV-03")]
public sealed class StockOpeningImportTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private const string Api = "/api/v1/inventory";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Company(Guid Id)
    {
        public Caller Admin => new(TestTokens.ForTenant(Id, "user-1"));
    }

    private sealed record Caller(string Token);


    [Fact]
    public async Task A_sheet_submits_one_opening_balance_and_posts_nothing()
    {
        var (company, store) = await WorldAsync();

        var errors = await CommitAsync(company, [Cells("Magasin", "HUILE", "10", "5"), Cells("magasin", "huile", "2", "6")]);

        errors.GetArrayLength().Should().Be(0);
        var openings = await GetAsync(company, At($"{Api}/warehouses/{store}/openings"));
        var opening = openings.GetProperty("items").EnumerateArray().Should().ContainSingle().Which;
        (opening.GetProperty("status").GetString(), opening.GetProperty("lines").GetArrayLength(), opening.GetProperty("total").GetDecimal()).Should().Be(("submitted", 2, 62m));
        (await GetAsync(company, At($"{Api}/warehouses/{store}/stock"))).GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task A_wrong_row_says_which_cell_and_a_wrong_file_writes_nothing()
    {
        var (company, store) = await WorldAsync();

        var errors = await CommitAsync(company, [Cells("Magasin", "HUILE", "10", "5"), Cells("Magasin", "NOPE", "1", "1"), Cells("Magasin", "HUILE", "0", "5")]);

        errors.EnumerateArray().Select(e => (e.GetProperty("row").GetInt32(), e.GetProperty("column").GetString())).Should().Equal((3, "item"), (4, "quantity"));
        (await GetAsync(company, At($"{Api}/warehouses/{store}/openings"))).GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task A_file_is_for_one_store_and_the_store_must_exist()
    {
        var (company, _) = await WorldAsync();

        var two = await CommitAsync(company, [Cells("Magasin", "HUILE", "1", "5"), Cells("Autre", "HUILE", "1", "5")]);
        var unknown = await CommitAsync(company, [Cells("Absent", "HUILE", "1", "5")]);

        two.EnumerateArray().Should().ContainSingle().Which.GetProperty("code").GetString().Should().Be("inventory.opening_one_store");
        unknown.EnumerateArray().Should().ContainSingle().Which.GetProperty("column").GetString().Should().Be("store");
    }

    [Fact]
    public async Task A_store_with_an_opening_balance_waiting_takes_no_second_file()
    {
        var (company, _) = await WorldAsync();
        await CommitAsync(company, [Cells("Magasin", "HUILE", "1", "5")]);

        var again = await CommitAsync(company, [Cells("Magasin", "HUILE", "1", "5")]);

        again.EnumerateArray().Should().ContainSingle().Which.GetProperty("code").GetString().Should().Be("inventory.opening_pending");
    }

    [Fact]
    public async Task A_store_with_bins_needs_the_bin_of_every_row_by_its_code()
    {
        var (company, store) = await WorldAsync();
        await CreatedAsync(At($"{Api}/warehouses/{store}/bins"), company.Admin, new { code = "A-01" });

        var without = await CommitAsync(company, [Cells("Magasin", "HUILE", "1", "5")]);
        var unknown = await CommitAsync(company, [InBin(Cells("Magasin", "HUILE", "1", "5"), "Z-99")]);
        var placed = await CommitAsync(company, [InBin(Cells("Magasin", "HUILE", "1", "5"), " a-01 ")]);

        without.EnumerateArray().Should().ContainSingle().Which.GetProperty("column").GetString().Should().Be("bin");
        unknown.EnumerateArray().Should().ContainSingle().Which.GetProperty("code").GetString().Should().Be("inventory.bin_unknown");
        placed.GetArrayLength().Should().Be(0);
    }

    private static Dictionary<string, string> InBin(Dictionary<string, string> cells, string bin)
    {
        cells["bin"] = bin;
        return cells;
    }

    private static Dictionary<string, string> Cells(string store, string item, string quantity, string price) =>
        new() { ["store"] = store, ["item"] = item, ["quantity"] = quantity, ["unitPrice"] = price };

    private async Task<JsonElement> CommitAsync(Company company, IReadOnlyList<Dictionary<string, string>> rows)
    {
        var response = await SendAsync(HttpMethod.Post, At("/test/opening-import?commit=true"), company.Admin, new { rows });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await Json(response)).GetProperty("errors");
    }

    private async Task<JsonElement> GetAsync(Company company, Uri path) => await Json(await SendAsync(HttpMethod.Get, path, company.Admin));

    private async Task<(Company Company, Guid Store)> WorldAsync()
    {
        var slug = $"t-{Guid.NewGuid():N}"[..20];
        var company = new Company(await CreatedAsync(At("/api/v1/tenancy/tenants"), new Caller(TestTokens.ForPlatformOperator()), new { slug, name = $"Carrière {slug}" }));
        var admin = company.Admin;
        var site = host.Sites.Add();
        var store = await CreatedAsync(At($"{Api}/warehouses"), admin, new { siteId = site, name = "Magasin", kind = "site" });
        await CreatedAsync(At($"{Api}/warehouses"), admin, new { siteId = site, name = "Autre", kind = "site" });
        await CreatedAsync(At($"{Api}/items"), admin, new { code = "HUILE", name = "Huile", category = "lubricant", unit = "l", tracking = "none" });
        return (company, store);
    }

    private async Task<Guid> CreatedAsync(Uri path, Caller caller, object body)
    {
        var response = await SendAsync(HttpMethod.Post, path, caller, body);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private static Uri At(string path) => new(path, UriKind.Relative);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri path, Caller caller, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (method != HttpMethod.Get)
        {
            request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", caller.Token);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
}
