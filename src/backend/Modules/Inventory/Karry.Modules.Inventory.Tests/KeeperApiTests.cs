using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Testing;

namespace Karry.Modules.Inventory.Tests;

/// <summary>Who is responsible for a store, and when (US-P5-INV-01 AC2).</summary>
[Trait("Story", "US-P5-INV-01")]
public sealed class KeeperApiTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_store_names_its_keepers_and_a_duty_is_ended_never_removed()
    {
        var (admin, store) = await StoreAsync();
        var (awa, moussa) = (host.Users.Add("Awa Traoré"), host.Users.Add("Moussa Keïta"));

        var first = await OkAsync(HttpMethod.Post, store, admin, new { userId = awa, from = "2026-01-01" });
        await OkAsync(HttpMethod.Post, store, admin, new { userId = moussa, from = "2026-03-01" });
        var ended = await OkAsync(HttpMethod.Post, $"{store}/{first.GetProperty("id").GetGuid()}/end", admin, new { lastDay = "2026-06-30" });
        await OkAsync(HttpMethod.Post, store, admin, new { userId = awa, from = "2026-07-01", to = "2026-07-31" });
        var listed = (await OkAsync(HttpMethod.Get, store, admin)).GetProperty("items").EnumerateArray().ToList();

        var offered = (await OkAsync(HttpMethod.Get, store.Replace("/keepers", "/keeper-candidates", StringComparison.Ordinal), admin))
            .GetProperty("items").EnumerateArray().Select(p => p.GetProperty("name").GetString()).ToList();

        offered.Should().Contain(["Awa Traoré", "Moussa Keïta"]);
        ended.GetProperty("to").GetString().Should().Be("2026-06-30");
        listed.Select(k => (k.GetProperty("name").GetString(), k.GetProperty("from").GetString())).Should().Equal(
            ("Awa Traoré", "2026-07-01"), ("Moussa Keïta", "2026-03-01"), ("Awa Traoré", "2026-01-01"));
    }

    [Fact]
    public async Task A_wrong_duty_says_why()
    {
        var (admin, store) = await StoreAsync();
        var awa = host.Users.Add("Awa Traoré");
        var first = await OkAsync(HttpMethod.Post, store, admin, new { userId = awa, from = "2026-01-01", to = "2026-01-31" });
        await OkAsync(HttpMethod.Post, store, admin, new { userId = awa, from = "2026-02-01" });
        var end = $"{store}/{first.GetProperty("id").GetGuid()}/end";

        (await CodeAsync(store, admin, new { userId = awa, from = "2026-01-31" })).Should().Be((HttpStatusCode.Conflict, "inventory.keeper_overlaps"));
        (await CodeAsync(end, admin, new { lastDay = "2026-02-01" })).Should().Be((HttpStatusCode.Conflict, "inventory.keeper_overlaps"));
        (await CodeAsync(end, admin, new { lastDay = "2025-12-31" })).Should().Be((HttpStatusCode.BadRequest, "inventory.keeper_dates_invalid"));
        (await CodeAsync(store, admin, new { userId = awa })).Should().Be((HttpStatusCode.BadRequest, "inventory.keeper_dates_invalid"));
        (await CodeAsync(store, admin, new { userId = Guid.NewGuid(), from = "2026-01-01" })).Should().Be((HttpStatusCode.BadRequest, "inventory.keeper_unknown_user"));
        (await CodeAsync($"{store}/{Guid.NewGuid()}/end", admin, new { lastDay = "2026-02-01" })).Should().Be((HttpStatusCode.NotFound, "inventory.keeper_not_found"));
    }

    [Fact]
    public async Task Someone_who_left_is_given_no_duty_and_the_one_they_had_is_still_ended()
    {
        var (admin, store) = await StoreAsync();
        var awa = host.Users.Add("Awa Traoré");
        var duty = await OkAsync(HttpMethod.Post, store, admin, new { userId = awa, from = "2026-01-01" });
        host.Users.Leave(awa);

        var ended = await OkAsync(HttpMethod.Post, $"{store}/{duty.GetProperty("id").GetGuid()}/end", admin, new { lastDay = "2026-06-30" });

        (ended.GetProperty("name").GetString(), ended.GetProperty("to").GetString()).Should().Be(("Awa Traoré", "2026-06-30"));
        (await CodeAsync(store, admin, new { userId = awa, from = "2026-07-01" })).Should().Be((HttpStatusCode.BadRequest, "inventory.keeper_unknown_user"));
    }

    [Fact]
    public async Task A_storekeeper_reads_the_duties_and_does_not_change_them_and_another_company_sees_nothing()
    {
        var (admin, store) = await StoreAsync();
        var (stranger, _) = await StoreAsync();
        var storekeeper = admin with { Token = TestTokens.ForTenant(admin.Tenant, InventoryHost.Storekeeper) };
        var request = new { userId = host.Users.Add("Awa Traoré"), from = "2026-01-01" };

        (await OkAsync(HttpMethod.Get, store, storekeeper)).GetProperty("items").GetArrayLength().Should().Be(0);
        (await SendAsync(HttpMethod.Post, store, storekeeper, request)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Get, store, stranger)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Post, store, stranger, request)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private sealed record Caller(Guid Tenant, string Token);

    /// <summary>A company with one store, and the address of the store's duties.</summary>
    private async Task<(Caller Admin, string Keepers)> StoreAsync()
    {
        var slug = $"k-{Guid.NewGuid():N}"[..20];
        var platform = new Caller(Guid.Empty, TestTokens.ForPlatformOperator());
        var company = await OkAsync(HttpMethod.Post, "/api/v1/tenancy/tenants", platform, new { slug, name = $"Carrière {slug}" });
        var tenant = company.GetProperty("id").GetGuid();
        var admin = new Caller(tenant, TestTokens.ForTenant(tenant));
        var store = await OkAsync(HttpMethod.Post, "/api/v1/inventory/warehouses", admin, new { siteId = host.Sites.Add(), name = "Magasin", kind = "site" });
        return (admin, $"/api/v1/inventory/warehouses/{store.GetProperty("id").GetGuid()}/keepers");
    }

    private async Task<JsonElement> OkAsync(HttpMethod method, string path, Caller caller, object? body = null)
    {
        var response = await SendAsync(method, path, caller, body);
        response.IsSuccessStatusCode.Should().BeTrue($"{path} answered {response.StatusCode}");
        return await JsonAsync(response);
    }

    private async Task<(HttpStatusCode Status, string? Code)> CodeAsync(string path, Caller caller, object body)
    {
        var response = await SendAsync(HttpMethod.Post, path, caller, body);
        return (response.StatusCode, (await JsonAsync(response)).GetProperty("code").GetString());
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Caller caller, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        if (method != HttpMethod.Get)
        {
            request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", caller.Token);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
}
