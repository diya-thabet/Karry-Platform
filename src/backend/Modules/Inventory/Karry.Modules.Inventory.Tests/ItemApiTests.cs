using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Testing;

namespace Karry.Modules.Inventory.Tests;

/// <summary>The items over HTTP (US-P5-INV-02): the company's one list.</summary>
[Trait("Story", "US-P5-INV-02")]
public sealed class ItemApiTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private static readonly Uri Items = new("/api/v1/inventory/items", UriKind.Relative);

    private static Uri Item(Guid id, string action = "") => new($"{Items}/{id}{action}", UriKind.Relative);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Oil(string code = "HUILE-15W40", string name = "Huile moteur") => new
    {
        code,
        name,
        category = "lubricant",
        unit = "l",
        tracking = "lot",
        criticality = "A",
        packs = new[] { new { name = "Fût", quantity = 208.198m } },
    };

    [Fact]
    public async Task An_item_is_added_read_back_exactly_changed_and_archived()
    {
        var (tenant, admin) = await TenantAsync();

        var created = await SendAsync(HttpMethod.Post, Items, admin, Oil());
        var id = (await Json(created)).GetProperty("id").GetGuid();
        var read = await SendAsync(HttpMethod.Get, Item(id), admin);
        using var change = Request(HttpMethod.Put, Item(id), admin, Oil(name: "Huile moteur 15W40"));
        change.Headers.IfMatch.Add(read.Headers.ETag!);
        var changed = await host.Client.SendAsync(change, Ct);
        await SendAsync(HttpMethod.Post, Item(id, "/archive"), admin);

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        (await Json(read)).GetProperty("sheet").GetProperty("packs")[0].GetProperty("quantity").GetDecimal().Should().Be(208.198m);
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(await SendAsync(HttpMethod.Get, Items, admin))).GetProperty("items").GetArrayLength().Should().Be(0);
        tenant.Should().NotBeEmpty();
    }

    [Fact]
    public async Task A_code_is_taken_once_in_a_company()
    {
        var (_, admin) = await TenantAsync();
        var (_, other) = await TenantAsync();
        await SendAsync(HttpMethod.Post, Items, admin, Oil());

        var again = await SendAsync(HttpMethod.Post, Items, admin, Oil("huile-15w40", "Autre"));
        var elsewhere = await SendAsync(HttpMethod.Post, Items, other, Oil());

        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(again)).GetProperty("code").GetString().Should().Be("inventory.item_code_taken");
        elsewhere.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_storekeeper_of_one_site_reads_the_list_and_does_not_change_it()
    {
        var (tenant, admin) = await TenantAsync();
        await SendAsync(HttpMethod.Post, Items, admin, Oil());
        host.SiteOf[InventoryHost.Storekeeper] = host.Sites.Add();
        var storekeeper = TestTokens.ForTenant(tenant, InventoryHost.Storekeeper);

        var listed = await SendAsync(HttpMethod.Get, Items, storekeeper);
        var added = await SendAsync(HttpMethod.Post, Items, storekeeper, Oil("AUTRE"));

        (await Json(listed)).GetProperty("items").GetArrayLength().Should().Be(1);
        added.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private async Task<(Guid Tenant, string Token)> TenantAsync()
    {
        var slug = $"t-{Guid.NewGuid():N}"[..20];
        var response = await SendAsync(
            HttpMethod.Post, new Uri("/api/v1/tenancy/tenants", UriKind.Relative), TestTokens.ForPlatformOperator(), new { slug, name = $"Carrière {slug}" });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var tenant = (await Json(response)).GetProperty("id").GetGuid();
        return (tenant, TestTokens.ForTenant(tenant));
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri path, string token, object? body = null)
    {
        using var request = Request(method, path, token, body);
        return await host.Client.SendAsync(request, Ct);
    }

    private static HttpRequestMessage Request(HttpMethod method, Uri path, string token, object? body)
    {
        var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (method != HttpMethod.Get)
        {
            request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
}
