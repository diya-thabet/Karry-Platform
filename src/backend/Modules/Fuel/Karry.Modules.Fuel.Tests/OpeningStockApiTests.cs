using System.Globalization;
using System.Net;
using System.Text.Json;
using Karry.Testing;
using Npgsql;

namespace Karry.Modules.Fuel.Tests;

/// <summary>
/// The opening stock over HTTP (US-P3-FUEL-01 AC2): the dip read with the table in force, declared after a fresh
/// sign-in, never changed, corrected only with a reason, every declaration in the ledger.
/// </summary>
[Trait("Story", "US-P3-FUEL-01")]
public sealed class OpeningStockApiTests(FuelHost host) : IClassFixture<FuelHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    [Fact]
    public async Task The_opening_stock_is_read_from_the_dip_signed_in_the_ledger_and_corrected_only_with_a_reason()
    {
        var tenant = await TenantAsync();
        var admin = SignedIn(tenant, "keeper-1");
        var storage = await StorageAsync(admin);
        var opening = $"{storage}/opening-stock";

        (await Code(await admin.PostAsync(opening, new { dipCm = 50m }))).Should().Be("fuel.calibration_none");
        (await admin.PostAsync($"{storage}/calibrations", new { effectiveFrom = Today.AddDays(-3), csv = "0;0\n100;1000" })).EnsureSuccessStatusCode();
        (await Code(await admin.PostAsync(opening, new { dipCm = 50m, on = Today.AddDays(1) }))).Should().Be("fuel.opening_future_date");
        (await Code(await admin.PostAsync(opening, new { }))).Should().Be("fuel.dip_missing");

        var first = await admin.PostAsync(opening, new { dipCm = 42.5m, on = Today.AddDays(-1), reason = "ignored on the first" });
        first.StatusCode.Should().Be(HttpStatusCode.Created);
        var recorded = await Json(first);
        recorded.GetProperty("litres").GetDecimal().Should().Be(425m);
        recorded.GetProperty("recordedBy").GetString().Should().Be("keeper-1");
        recorded.GetProperty("reason").ValueKind.Should().Be(JsonValueKind.Null);

        (await Code(await admin.PostAsync(opening, new { dipCm = 43m }))).Should().Be("fuel.opening_reason_invalid");
        (await admin.PostAsync(opening, new { dipCm = 43m, reason = "Dip stick misread" })).StatusCode.Should().Be(HttpStatusCode.Created);
        var history = (await Json(await admin.GetAsync(opening))).GetProperty("items").EnumerateArray().ToList();
        history.Select(o => o.GetProperty("litres").GetDecimal()).Should().Equal(425m, 430m);

        var change = async () => await LedgerAsync($"UPDATE fuel.opening_stocks SET litres = 1 WHERE tenant_id = '{tenant}' RETURNING 'x'");
        (await change.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Contain("append-only");
        (await LedgerAsync($"SELECT count(*)::text FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'fuel.opening_stock_recorded.v1'"))
            .Should().Be("2");

        (await admin.PostAsync($"{storage}/archive")).EnsureSuccessStatusCode();
        (await Code(await admin.PostAsync(opening, new { dipCm = 43m, reason = "Dip stick misread" }))).Should().Be("fuel.storage_archived");
    }

    [Fact]
    public async Task Declaring_a_stock_needs_a_fresh_sign_in_and_the_right_to_do_it()
    {
        var tenant = await TenantAsync();
        var admin = SignedIn(tenant, "keeper-1");
        var storage = await StorageAsync(admin);
        var stale = new Person(host.Client, TestTokens.ForTenant(tenant));
        var attendant = SignedIn(tenant, FuelHost.Attendant);

        (await Code(await stale.PostAsync($"{storage}/opening-stock", new { dipCm = 1m }))).Should().Be("auth.step_up_required");
        (await attendant.PostAsync($"{storage}/opening-stock", new { dipCm = 1m })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private Person SignedIn(Guid tenant, string subject) => new(
        host.Client,
        TestTokens.Create(
            subject,
            ("tenant_id", tenant.ToString()),
            ("auth_time", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture))));

    private async Task<Guid> TenantAsync()
    {
        var slug = $"o-{Guid.NewGuid():N}"[..20];
        var platform = new Person(host.Client, TestTokens.ForPlatformOperator());
        return (await Json(await platform.PostAsync("/api/v1/tenancy/tenants", new { slug, name = slug }))).GetProperty("id").GetGuid();
    }

    /// <summary>A tank on a new site (on UTC).</summary>
    private static async Task<string> StorageAsync(Person admin)
    {
        var site = await admin.PostAsync("/api/v1/organization/sites", new
        {
            code = "NORD",
            name = "Carrière Nord",
            type = "quarry",
            address = new { line = "Route de Bizerte km 12", city = "Tunis", region = (string?)null, postalCode = "1000", country = "TN" },
            location = new { latitude = 36.8045, longitude = 10.0056 },
            boundary = (object?)null,
            timeZone = "UTC",
            currency = (string?)null,
        });
        var storage = await admin.PostAsync("/api/v1/fuel/storages", new
        {
            siteId = (await Json(site)).GetProperty("id").GetGuid(),
            code = "T-01",
            kind = "tank",
            product = "diesel",
            name = "Cuve",
            capacityLitres = 5000m,
        });
        return $"/api/v1/fuel/storages/{(await Json(storage)).GetProperty("id").GetGuid()}";
    }

    private async Task<string> LedgerAsync(FormattableString sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql.ToString(CultureInfo.InvariantCulture), connection);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<string> Code(HttpResponseMessage response) => (await Json(response)).GetProperty("code").GetString()!;

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
}
