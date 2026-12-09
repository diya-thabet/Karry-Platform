using System.Net;
using System.Text.Json;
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
        var (tenant, admin) = await TenantAsync();
        var site = await SiteAsync(admin);

        var created = await admin.PostAsync(Storages, Tank(site));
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
        var changed = await Json(await admin.PutAsync(url, change, new(first)));
        changed.GetProperty("name").GetString().Should().Be("Cuve nord");
        changed.GetProperty("meterSerial").ValueKind.Should().Be(JsonValueKind.Null);
        (await admin.PutAsync(url, change)).StatusCode.Should().Be(HttpStatusCode.OK, "unchanged: nothing is saved");

        var stale = await admin.PutAsync(url, new { name = "Autre", capacityLitres = 1m }, new(first));
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(stale)).GetProperty("code").GetString().Should().Be("request.version_conflict");

        (await Json(await admin.PostAsync($"{url}/archive"))).GetProperty("status").GetString().Should().Be("archived");
        (await Items(await admin.GetAsync(Storages))).Should().BeEmpty();
        (await Items(await admin.GetAsync($"{Storages}?includeArchived=true&siteId={site}"))).Should().ContainSingle();
        (await Json(await admin.PostAsync($"{url}/restore"))).GetProperty("status").GetString().Should().Be("active");
        (await Json(await admin.GetAsync(url))).GetProperty("capacityLitres").GetDecimal().Should().Be(21000m);

        var taken = await admin.PostAsync(Storages, Tank(site));
        taken.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(taken)).GetProperty("code").GetString().Should().Be("fuel.storage_code_taken");

        (await LedgerAsync(tenant)).Should().Be(
            "fuel.storage_registered.v1,fuel.storage_changed.v1,fuel.storage_archived.v1,fuel.storage_restored.v1");
    }

    [Fact]
    public async Task Invalid_input_is_refused_with_its_code()
    {
        var (_, admin) = await TenantAsync();
        var site = await SiteAsync(admin);
        (string Field, object Value, string Code)[] cases =
        [
            ("code", "bad code", "fuel.storage_code_invalid"),
            ("kind", "barrel", "fuel.storage_kind_invalid"),
            ("product", "1", "fuel.storage_product_invalid"),
            ("name", " ", "fuel.storage_name_invalid"),
            ("capacityLitres", 0m, "fuel.storage_capacity_invalid"),
            ("capacityLitres", 10.005m, "fuel.storage_capacity_invalid"),
            ("meterSerial", new string('9', 51), "fuel.storage_meter_invalid"),
            ("siteId", Guid.NewGuid(), "fuel.site_invalid"),
        ];

        foreach (var (field, value, code) in cases)
        {
            var body = Tank(site);
            body[field] = value;

            var refused = await admin.PostAsync(Storages, body);

            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest, field);
            (await Json(refused)).GetProperty("code").GetString().Should().Be(code);
        }
    }

    [Fact]
    public async Task A_site_manager_sees_and_manages_only_the_storages_of_their_site_and_an_attendant_only_reads()
    {
        var (tenant, admin) = await TenantAsync();
        var mine = await SiteAsync(admin);
        var other = await SiteAsync(admin);
        var near = (await Json(await admin.PostAsync(Storages, Tank(mine)))).GetProperty("id").GetGuid();
        var far = (await Json(await admin.PostAsync(Storages, SecondTank(other)))).GetProperty("id").GetGuid();
        host.SiteOf[FuelHost.SiteManager] = mine;
        host.SiteOf[FuelHost.Attendant] = mine;
        var manager = new Person(host.Client, TestTokens.ForTenant(tenant, FuelHost.SiteManager));
        var attendant = new Person(host.Client, TestTokens.ForTenant(tenant, FuelHost.Attendant));
        var change = new { name = "Cuve", capacityLitres = 100m };

        (await Items(await manager.GetAsync(Storages))).Select(s => s.GetProperty("code").GetString()).Should().Equal("T-01");
        (await manager.GetAsync($"{Storages}/{far}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await manager.PutAsync($"{Storages}/{far}", change)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await manager.PostAsync($"{Storages}/{far}/archive")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await manager.PostAsync(Storages, Tank(other))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await manager.PutAsync($"{Storages}/{near}", change)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await attendant.GetAsync($"{Storages}/{near}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await attendant.PutAsync($"{Storages}/{near}", change)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private static Dictionary<string, object?> Tank(Guid site) => new()
    {
        ["siteId"] = site,
        ["code"] = "t-01",
        ["kind"] = "Tank",
        ["product"] = "adblue",
        ["name"] = " Cuve atelier ",
        ["capacityLitres"] = 20000.50m,
        ["meterSerial"] = "TZ-881",
    };

    /// <summary>A tank with a code of its own.</summary>
    private static Dictionary<string, object?> SecondTank(Guid site)
    {
        var tank = Tank(site);
        tank["code"] = "T-02";
        return tank;
    }

    private static async Task<Guid> SiteAsync(Person admin)
    {
        var code = $"S{Guid.NewGuid():N}"[..8].ToUpperInvariant();
        var response = await admin.PostAsync("/api/v1/organization/sites", new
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

    private async Task<(Guid Tenant, Person Admin)> TenantAsync()
    {
        var slug = $"s-{Guid.NewGuid():N}"[..20];
        var platform = new Person(host.Client, TestTokens.ForPlatformOperator());
        var response = await platform.PostAsync("/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var tenant = (await Json(response)).GetProperty("id").GetGuid();
        return (tenant, new Person(host.Client, TestTokens.ForTenant(tenant)));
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

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    private static async Task<IReadOnlyList<JsonElement>> Items(HttpResponseMessage response) =>
        [.. (await Json(response)).GetProperty("items").EnumerateArray()];
}
