using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Fuel.Application;
using Karry.Testing;
using Npgsql;

namespace Karry.Modules.Fuel.Tests;

/// <summary>
/// A tank dip signed on a tablet (US-P3-FUEL-04 AC1, ADR-0046): the tablet signs the dip and its photo, the server reads
/// the litres from the table in force that day. A signed dip is kept, flagged when something is off, never refused for it.
/// </summary>
[Trait("Story", "US-P3-FUEL-04")]
public sealed class DipCommandTests(FuelHost host) : IClassFixture<FuelHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-010")]
    public async Task A_signed_dip_is_read_in_litres_ledgered_listed_and_sent_again_stores_nothing_new()
    {
        var yard = await YardAsync();
        (await yard.Admin.PostAsync($"{yard.Storage}/calibrations", new { effectiveFrom = Today.AddDays(-2), csv = "0;0\n100;1000" })).EnsureSuccessStatusCode();
        var dip = Dip(yard.StorageId, 425);
        var payload = yard.Tablet.Signed(dip, DipRecordType, "dipId");

        var outcome = await yard.Tablet.SendAsync(DipCommand, payload);

        var id = Guid.Parse(dip["dipId"]!.GetValue<string>());
        outcome.Should().Be(new HandlerOutcome.Accepted(id));
        var stored = (await Json(await yard.Admin.GetAsync($"{yard.Storage}/dips"))).GetProperty("items").EnumerateArray().Single();
        (stored.GetProperty("dipCm").GetDecimal(), stored.GetProperty("litres").GetDecimal(), stored.GetProperty("calibrationNumber").GetInt32()).Should().Be((42.5m, 425m, 1));
        stored.GetProperty("flags").GetArrayLength().Should().Be(0);
        stored.GetProperty("signerId").GetGuid().Should().Be(yard.Tablet.Signer);

        (await yard.Tablet.SendAsync(DipCommand, payload)).Should().Be(new HandlerOutcome.Accepted(id), "the same command again");
        (await yard.Tablet.SendAsync(DipCommand, yard.Tablet.Signed(dip, DipRecordType, "dipId"))).Should().Be(new HandlerOutcome.Rejected("fuel.dip_exists", false), "other envelope, same ID");
        (await Items(await yard.Admin.GetAsync($"{yard.Storage}/dips"))).Should().ContainSingle();
        (await ScalarAsync($"SELECT string_agg(event_type, ',' ORDER BY seq) FROM audit.ledger_entries WHERE tenant_id = '{yard.Tenant}' AND event_type LIKE 'fuel.dip%'"))
            .Should().Be("fuel.dip_recorded.v1");
        var change = async () => await ScalarAsync($"UPDATE fuel.dips SET dip_mm = 1 WHERE tenant_id = '{yard.Tenant}' RETURNING 'x'");
        (await change.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Contain("append-only");
    }

    [Fact]
    public async Task A_dip_with_something_off_is_stored_with_its_flags_never_refused()
    {
        var yard = await YardAsync();
        var noTable = Dip(yard.StorageId, 300);
        (await yard.Tablet.SendAsync(DipCommand, yard.Tablet.Signed(noTable, DipRecordType, "dipId"))).Should().BeOfType<HandlerOutcome.Conflict>();

        (await yard.Admin.PostAsync($"{yard.Storage}/calibrations", new { effectiveFrom = Today.AddDays(-2), csv = "0;0\n100;1000" })).EnsureSuccessStatusCode();
        var tooHigh = Dip(yard.StorageId, 1500);
        (await yard.Tablet.SendAsync(DipCommand, yard.Tablet.Signed(tooHigh, DipRecordType, "dipId"))).Should().BeOfType<HandlerOutcome.Conflict>();

        var elsewhere = host.Tablet(yard.Tenant, await SiteAsync(yard.Admin));
        (await elsewhere.SendAsync(DipCommand, elsewhere.Signed(Dip(yard.StorageId, 200), DipRecordType, "dipId"))).Should().BeOfType<HandlerOutcome.Conflict>();

        host.Signers.TurnAway(yard.Tablet.Signer);
        (await yard.Tablet.SendAsync(DipCommand, yard.Tablet.Signed(Dip(yard.StorageId, 200), DipRecordType, "dipId"))).Should().BeOfType<HandlerOutcome.Conflict>();

        var kept = await Items(await yard.Admin.GetAsync($"{yard.Storage}/dips"));
        kept.Select(d => string.Join(' ', d.GetProperty("flags").EnumerateArray().Select(f => f.GetString()))).Should().BeEquivalentTo(
            ["NO_CALIBRATION", "DIP_OUT_OF_RANGE", "STORAGE_NOT_ON_SITE", "SIGNER_NOT_ALLOWED"]);
        kept.Single(d => d.GetProperty("flags")[0].GetString() == "NO_CALIBRATION").GetProperty("litres").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_record_that_is_not_what_the_tablet_signs_is_refused_for_good()
    {
        var yard = await YardAsync();
        var invalid = new HandlerOutcome.Rejected("fuel.dip_invalid", false);

        async Task<HandlerOutcome> SendAsync(Action<JsonObject> change)
        {
            var dip = Dip(yard.StorageId, 425);
            change(dip);
            return await yard.Tablet.SendAsync(DipCommand, yard.Tablet.Signed(dip, DipRecordType, "dipId"));
        }

        (await SendAsync(d => d["litres"] = 425)).Should().Be(invalid, "the tablet never sends litres");
        (await SendAsync(d => d["dipMm"] = 20_001)).Should().Be(invalid);
        (await SendAsync(d => d["dipMm"] = -1)).Should().Be(invalid);
        (await SendAsync(d => d["photo"] = "not a hash")).Should().Be(invalid);
        (await SendAsync(d => d["storageId"] = Guid.NewGuid().ToString())).Should().Be(new HandlerOutcome.Rejected("fuel.storage_unknown", false));

        var other = Dip(yard.StorageId, 425);
        var payload = yard.Tablet.Signed(other, DipRecordType, "dipId");
        payload["envelope"]!["recordId"] = Guid.NewGuid().ToString();
        (await yard.Tablet.SendAsync(DipCommand, payload)).Should().Be(new HandlerOutcome.Rejected("fuel.envelope_mismatch", false));
    }

    private const string DipCommand = RecordDip.Name;

    private const string DipRecordType = DipRecord.Type;

    private static JsonObject Dip(Guid storage, int mm) => new()
    {
        ["dipId"] = Guid.CreateVersion7().ToString(),
        ["storageId"] = storage.ToString(),
        ["dipMm"] = mm,
        ["at"] = DateTimeOffset.UtcNow.AddMinutes(-5).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
        ["photo"] = "sha256:" + new string('c', 64),
    };

    internal static async Task<Guid> SiteAsync(Person admin)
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
            timeZone = "UTC",
            currency = (string?)null,
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    /// <summary>A company with a site (on UTC), a tank on it and the attendant's tablet there.</summary>
    private async Task<Yard> YardAsync()
    {
        var slug = $"d-{Guid.NewGuid():N}"[..20];
        var platform = new Person(host.Client, TestTokens.ForPlatformOperator());
        var tenant = (await Json(await platform.PostAsync("/api/v1/tenancy/tenants", new { slug, name = slug }))).GetProperty("id").GetGuid();
        var admin = new Person(host.Client, TestTokens.ForTenant(tenant));
        var site = await SiteAsync(admin);
        var storage = await admin.PostAsync("/api/v1/fuel/storages", new { siteId = site, code = "T-01", kind = "tank", product = "diesel", name = "Cuve", capacityLitres = 5000m });
        var id = (await Json(storage)).GetProperty("id").GetGuid();
        return new Yard(admin, $"/api/v1/fuel/storages/{id}", host.Tablet(tenant, site)) { Tenant = tenant, StorageId = id };
    }

    private async Task<string> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    private static async Task<IReadOnlyList<JsonElement>> Items(HttpResponseMessage response) =>
        [.. (await Json(response)).GetProperty("items").EnumerateArray()];

    private sealed record Yard(Person Admin, string Storage, Tablet Tablet)
    {
        public Guid Tenant { get; init; }

        public Guid StorageId { get; init; }
    }
}
