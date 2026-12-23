using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Testing;
using Npgsql;

namespace Karry.Modules.Inventory.Tests;

/// <summary>The stores over HTTP (US-P5-INV-01): kept per company, ledgered, limited by the plan and the site.</summary>
[Trait("Story", "US-P5-INV-01")]
public sealed class WarehouseApiTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private static readonly Uri Stores = new("/api/v1/inventory/warehouses", UriKind.Relative);

    private static Uri Store(Guid id, string action = "") => new($"{Stores}/{id}{action}", UriKind.Relative);

    /// <summary>Someone signed in to a company.</summary>
    private sealed record Caller(Guid Tenant, string Token);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object New(Guid site, string name = "Magasin Général", string kind = "central") => new { siteId = site, name, kind };

    [Fact]
    public async Task A_store_is_added_changed_archived_restored_and_each_change_ledgered()
    {
        var admin = await TenantAsync();
        var site = host.Sites.Add();

        var id = await CreatedAsync(admin, New(site));
        var changed = await ChangeAsync(admin, id, new { name = "Magasin Central", kind = "central" });
        var archived = await SendAsync(HttpMethod.Post, Store(id, "/archive"), admin);
        var listed = await Items(await SendAsync(HttpMethod.Get, Stores, admin));
        var restored = await SendAsync(HttpMethod.Post, Store(id, "/restore"), admin);

        changed.Should().Be(HttpStatusCode.OK);
        (await Json(archived)).GetProperty("status").GetString().Should().Be("archived");
        listed.Should().BeEmpty("an archived store leaves the default list");
        var read = await Json(restored);
        (read.GetProperty("name").GetString(), read.GetProperty("siteId").GetGuid()).Should().Be(("Magasin Central", site));
        (await LedgerAsync(admin.Tenant)).Should().Be(
            "inventory.warehouse_created.v1,inventory.warehouse_changed.v1,inventory.warehouse_archived.v1,inventory.warehouse_restored.v1");
    }

    [Fact]
    public async Task A_name_is_taken_once_whatever_the_capitals_and_a_wrong_request_says_why()
    {
        var admin = await TenantAsync();
        var site = host.Sites.Add();
        await CreatedAsync(admin, New(site, "Dépôt", "site"));

        (await CodeAsync(admin, New(site, "DÉPÔT", "site"))).Should().Be((HttpStatusCode.Conflict, "inventory.warehouse_name_taken"));
        (await CodeAsync(admin, New(site, " ", "site"))).Should().Be((HttpStatusCode.BadRequest, "inventory.warehouse_name_invalid"));
        (await CodeAsync(admin, New(site, "Atelier", "fuel"))).Should().Be((HttpStatusCode.BadRequest, "inventory.warehouse_kind_unknown"));
        (await CodeAsync(admin, New(Guid.NewGuid()))).Should().Be((HttpStatusCode.BadRequest, "inventory.site_not_found"));
        (await CodeAsync(admin, New(host.Sites.Add(isArchived: true)))).Should().Be((HttpStatusCode.BadRequest, "inventory.site_not_found"));
    }

    [Fact]
    public async Task Without_several_stores_a_site_has_one_and_none_is_central()
    {
        var admin = await TenantAsync();
        host.OneStorePlan.Add(admin.Tenant);
        var site = host.Sites.Add();

        (await CodeAsync(admin, New(site))).Should().Be((HttpStatusCode.Forbidden, "inventory.central_not_in_plan"));
        var first = await CreatedAsync(admin, New(site, "Magasin", "site"));
        (await CodeAsync(admin, New(site, "Atelier", "workshop"))).Should().Be((HttpStatusCode.Forbidden, "inventory.one_store_per_site"));
        await CreatedAsync(admin, New(host.Sites.Add(), "Magasin Sud", "site"));
        (await ChangeAsync(admin, first, new { name = "Magasin", kind = "central" })).Should().Be(HttpStatusCode.Forbidden);

        await SendAsync(HttpMethod.Post, Store(first, "/archive"), admin);
        await CreatedAsync(admin, New(site, "Atelier", "workshop"));
        (await SendAsync(HttpMethod.Post, Store(first, "/restore"), admin)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_quarantine_store_does_not_count_against_the_one_store_of_a_site()
    {
        var admin = await TenantAsync();
        host.OneStorePlan.Add(admin.Tenant);
        var site = host.Sites.Add();

        var quarantine = await CreatedAsync(admin, New(site, "Quarantaine", "quarantine"));
        await CreatedAsync(admin, New(site, "Magasin", "site"));
        (await CodeAsync(admin, New(site, "Atelier", "workshop"))).Should().Be((HttpStatusCode.Forbidden, "inventory.one_store_per_site"));
        await SendAsync(HttpMethod.Post, Store(quarantine, "/archive"), admin);

        (await SendAsync(HttpMethod.Post, Store(quarantine, "/restore"), admin)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_quarantine_store_stays_one_and_no_other_becomes_one()
    {
        var admin = await TenantAsync();
        var site = host.Sites.Add();
        var (quarantine, store) = (await CreatedAsync(admin, New(site, "Quarantaine", "quarantine")), await CreatedAsync(admin, New(site, "Magasin", "site")));

        (await ChangeAsync(admin, quarantine, new { name = "Quarantaine", kind = "site" })).Should().Be(HttpStatusCode.Conflict);
        (await ChangeAsync(admin, store, new { name = "Magasin", kind = "quarantine" })).Should().Be(HttpStatusCode.Conflict);
        (await ChangeAsync(admin, quarantine, new { name = "Pièces usées", kind = "quarantine" })).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_site_manager_keeps_and_sees_the_stores_of_their_site_only()
    {
        var admin = await TenantAsync();
        var (own, other) = (host.Sites.Add(), host.Sites.Add());
        var elsewhere = await CreatedAsync(admin, New(other, "Magasin Sud", "site"));
        var manager = admin with { Token = TestTokens.ForTenant(admin.Tenant, InventoryHost.SiteManager) };
        host.SiteOf[InventoryHost.SiteManager] = own;

        await CreatedAsync(manager, New(own, "Magasin Nord", "site"));

        (await CodeAsync(manager, New(other, "Atelier", "workshop"))).Should().Be((HttpStatusCode.Forbidden, "inventory.site_forbidden"));
        (await Items(await SendAsync(HttpMethod.Get, Stores, manager))).Should().ContainSingle()
            .Which.GetProperty("name").GetString().Should().Be("Magasin Nord");
        (await SendAsync(HttpMethod.Get, Store(elsewhere), manager)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Post, Store(elsewhere, "/archive"), manager)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_storekeeper_reads_and_does_not_change_and_a_company_never_sees_anothers()
    {
        var admin = await TenantAsync();
        var site = host.Sites.Add();
        var id = await CreatedAsync(admin, New(site));
        var storekeeper = admin with { Token = TestTokens.ForTenant(admin.Tenant, InventoryHost.Storekeeper) };
        var stranger = await TenantAsync();

        (await Items(await SendAsync(HttpMethod.Get, Stores, storekeeper))).Should().ContainSingle();
        (await SendAsync(HttpMethod.Post, Store(id, "/archive"), storekeeper)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Items(await SendAsync(HttpMethod.Get, Stores, stranger))).Should().BeEmpty();
        (await SendAsync(HttpMethod.Get, Store(id), stranger)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private async Task<Caller> TenantAsync()
    {
        var slug = $"i-{Guid.NewGuid():N}"[..20];
        var platform = new Caller(Guid.Empty, TestTokens.ForPlatformOperator());
        var response = await SendAsync(HttpMethod.Post, new Uri("/api/v1/tenancy/tenants", UriKind.Relative), platform, new { slug, name = $"Carrière {slug}" });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var tenant = (await Json(response)).GetProperty("id").GetGuid();
        return new Caller(tenant, TestTokens.ForTenant(tenant));
    }

    private async Task<Guid> CreatedAsync(Caller caller, object body)
    {
        var response = await SendAsync(HttpMethod.Post, Stores, caller, body);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private async Task<(HttpStatusCode Status, string? Code)> CodeAsync(Caller caller, object body)
    {
        var response = await SendAsync(HttpMethod.Post, Stores, caller, body);
        return (response.StatusCode, (await Json(response)).GetProperty("code").GetString());
    }

    /// <summary>A change of a store, from the version just read.</summary>
    private async Task<HttpStatusCode> ChangeAsync(Caller caller, Guid id, object body)
    {
        var read = await SendAsync(HttpMethod.Get, Store(id), caller);
        using var request = Request(HttpMethod.Put, Store(id), caller, body);
        request.Headers.IfMatch.Add(read.Headers.ETag!);
        return (await host.Client.SendAsync(request, Ct)).StatusCode;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri path, Caller caller, object? body = null)
    {
        using var request = Request(method, path, caller, body);
        return await host.Client.SendAsync(request, Ct);
    }

    private static HttpRequestMessage Request(HttpMethod method, Uri path, Caller caller, object? body)
    {
        var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (method != HttpMethod.Get)
        {
            request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", caller.Token);
        return request;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    private static async Task<IReadOnlyList<JsonElement>> Items(HttpResponseMessage response) =>
        [.. (await Json(response)).GetProperty("items").EnumerateArray()];

    private async Task<string> LedgerAsync(Guid tenant)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"SELECT string_agg(event_type, ',' ORDER BY seq) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type LIKE 'inventory.%'", connection);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }
}
