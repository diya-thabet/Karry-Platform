using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Testing;
using Npgsql;

namespace Karry.Modules.Fuel.Tests;

/// <summary>
/// Tanks and bowsers over HTTP (US-P3-FUEL-01 AC1, ADR-0046): registered on a site, changed from the version read,
/// archived and restored, every change in the company's ledger, and seen only from one's own sites.
/// </summary>
[Trait("Story", "US-P3-FUEL-01")]
public sealed class StoragesApiTests(FuelHost host) : IClassFixture<FuelHost>
{
    private const string Storages = "/api/v1/fuel/storages";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_storage_is_registered_changed_archived_and_restored_every_change_ledgered()
    {
        var (tenant, token) = await TenantAsync();
        var site = await SiteAsync(token, "KAK");

        var created = await SendAsync(HttpMethod.Post, Storages, token, Tank(site, "t-01"));
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var storage = await Json(created);
        storage.GetProperty("code").GetString().Should().Be("T-01");
        storage.GetProperty("kind").GetString().Should().Be("tank");
        storage.GetProperty("product").GetString().Should().Be("adblue");
        storage.GetProperty("capacityLitres").GetDecimal().Should().Be(20000.50m);
        storage.GetProperty("meterSerial").GetString().Should().Be("TZ-881");
        storage.GetProperty("status").GetString().Should().Be("active");
        var url = $"{Storages}/{storage.GetProperty("id").GetGuid()}";
        var first = storage.GetProperty("version").GetString()!;

        var change = new { name = "Cuve nord", capacityLitres = 21000m };
        var changed = await Json(await SendAsync(HttpMethod.Put, url, token, change, first));
        changed.GetProperty("name").GetString().Should().Be("Cuve nord");
        changed.GetProperty("meterSerial").ValueKind.Should().Be(JsonValueKind.Null);
        (await SendAsync(HttpMethod.Put, url, token, change)).StatusCode.Should().Be(HttpStatusCode.OK, "unchanged: nothing is saved");

        var stale = await SendAsync(HttpMethod.Put, url, token, new { name = "Autre", capacityLitres = 1m }, first);
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(stale)).GetProperty("code").GetString().Should().Be("request.version_conflict");

        (await Json(await SendAsync(HttpMethod.Post, $"{url}/archive", token))).GetProperty("status").GetString().Should().Be("archived");
        (await Items(await SendAsync(HttpMethod.Get, Storages, token))).Should().BeEmpty();
        (await Items(await SendAsync(HttpMethod.Get, $"{Storages}?includeArchived=true&siteId={site}", token))).Should().ContainSingle();
        (await Json(await SendAsync(HttpMethod.Post, $"{url}/restore", token))).GetProperty("status").GetString().Should().Be("active");
        (await Json(await SendAsync(HttpMethod.Get, url, token))).GetProperty("capacityLitres").GetDecimal().Should().Be(21000m);

        var taken = await SendAsync(HttpMethod.Post, Storages, token, Tank(site, "T-01"));
        taken.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(taken)).GetProperty("code").GetString().Should().Be("fuel.storage_code_taken");

        (await LedgerAsync(tenant)).Should().Be(
            "fuel.storage_registered.v1,fuel.storage_changed.v1,fuel.storage_archived.v1,fuel.storage_restored.v1");
    }

    [Theory]
    [InlineData("code", "bad code", "fuel.storage_code_invalid")]
    [InlineData("kind", "barrel", "fuel.storage_kind_invalid")]
    [InlineData("product", "1", "fuel.storage_product_invalid")]
    [InlineData("name", " ", "fuel.storage_name_invalid")]
    [InlineData("capacityLitres", "0", "fuel.storage_capacity_invalid")]
    [InlineData("capacityLitres", "10.005", "fuel.storage_capacity_invalid")]
    [InlineData("meterSerial", "012345678901234567890123456789012345678901234567890", "fuel.storage_meter_invalid")]
    [InlineData("siteId", "11111111-1111-1111-1111-111111111111", "fuel.site_invalid")]
    public async Task Invalid_input_is_refused_with_its_code(string field, string value, string code)
    {
        var (_, token) = await TenantAsync();
        var body = Tank(await SiteAsync(token, "KAK"), "T-01");
        body[field] = field == "capacityLitres" ? decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture) : value;

        var refused = await SendAsync(HttpMethod.Post, Storages, token, body);

        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(refused)).GetProperty("code").GetString().Should().Be(code);
    }

    [Fact]
    public async Task A_site_manager_sees_and_manages_only_the_storages_of_their_site_and_an_attendant_only_reads()
    {
        var (tenant, token) = await TenantAsync();
        var mine = await SiteAsync(token, "KAK");
        var other = await SiteAsync(token, "SFX");
        var near = (await Json(await SendAsync(HttpMethod.Post, Storages, token, Tank(mine, "T-01")))).GetProperty("id").GetGuid();
        var far = (await Json(await SendAsync(HttpMethod.Post, Storages, token, Tank(other, "T-02")))).GetProperty("id").GetGuid();
        host.SiteOf[FuelHost.SiteManager] = mine;
        host.SiteOf[FuelHost.Attendant] = mine;
        var manager = TestTokens.ForTenant(tenant, FuelHost.SiteManager);
        var attendant = TestTokens.ForTenant(tenant, FuelHost.Attendant);
        var change = new { name = "Cuve", capacityLitres = 100m };

        (await Items(await SendAsync(HttpMethod.Get, Storages, manager))).Select(s => s.GetProperty("code").GetString()).Should().Equal("T-01");
        (await SendAsync(HttpMethod.Get, $"{Storages}/{far}", manager)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Put, $"{Storages}/{far}", manager, change)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Post, $"{Storages}/{far}/archive", manager)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Post, Storages, manager, Tank(other, "T-03"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SendAsync(HttpMethod.Put, $"{Storages}/{near}", manager, change)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Get, $"{Storages}/{near}", attendant)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Put, $"{Storages}/{near}", attendant, change)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private static Dictionary<string, object?> Tank(Guid site, string code) => new()
    {
        ["siteId"] = site,
        ["code"] = code,
        ["kind"] = "Tank",
        ["product"] = "adblue",
        ["name"] = " Cuve atelier ",
        ["capacityLitres"] = 20000.50m,
        ["meterSerial"] = "TZ-881",
    };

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

    private async Task<(Guid Tenant, string Token)> TenantAsync()
    {
        var slug = $"s-{Guid.NewGuid():N}"[..20];
        var response = await SendAsync(HttpMethod.Post, "/api/v1/tenancy/tenants", TestTokens.ForPlatformOperator(), new { slug, name = $"Carrière {slug}" });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var tenant = (await Json(response)).GetProperty("id").GetGuid();
        return (tenant, TestTokens.ForTenant(tenant));
    }

    private async Task<string> LedgerAsync(Guid tenant)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT string_agg(event_type, ',' ORDER BY seq) FROM audit.ledger_entries WHERE tenant_id = @tenant AND event_type LIKE 'fuel.%'", connection);
        command.Parameters.AddWithValue("tenant", tenant);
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

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    private static async Task<IReadOnlyList<JsonElement>> Items(HttpResponseMessage response) =>
        [.. (await Json(response)).GetProperty("items").EnumerateArray()];
}
