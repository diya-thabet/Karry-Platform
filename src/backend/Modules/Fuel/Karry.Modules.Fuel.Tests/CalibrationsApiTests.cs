using System.Globalization;
using System.Net;
using System.Text.Json;
using Karry.Testing;
using Npgsql;

namespace Karry.Modules.Fuel.Tests;

/// <summary>
/// A storage's calibration tables over HTTP (US-P3-FUEL-01 AC1, ADR-0046): imported from CSV, kept as versions that are
/// never changed, and a dip read with the version in force on the day.
/// </summary>
[Trait("Story", "US-P3-FUEL-01")]
public sealed class CalibrationsApiTests(FuelHost host) : IClassFixture<FuelHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    [Fact]
    public async Task A_new_table_starts_today_or_later_and_each_day_is_read_with_its_own()
    {
        var yard = await YardAsync();
        var tables = $"{yard.Storage}/calibrations";

        (await yard.Admin.GetAsync($"{yard.Storage}/calibration")).StatusCode.Should().Be(HttpStatusCode.NotFound, "no table yet");
        var first = await yard.Admin.PostAsync(tables, new { effectiveFrom = Today.AddDays(-10), csv = "0;0\n100;1000" });
        first.StatusCode.Should().Be(HttpStatusCode.Created);
        (await Json(first)).GetProperty("points")[1].GetProperty("litres").GetDecimal().Should().Be(1000m);

        var late = await yard.Admin.PostAsync(tables, new { effectiveFrom = Today.AddDays(-1), csv = "0;0\n100;2000" });
        (await Code(late)).Should().Be("fuel.calibration_past_date");
        (await yard.Admin.PostAsync(tables, new { effectiveFrom = Today.AddDays(5), csv = "0;0\n100;3000" })).StatusCode.Should().Be(HttpStatusCode.Created);
        (await yard.Admin.PostAsync(tables, new { csv = "0;0\n100;2000" })).StatusCode.Should().Be(HttpStatusCode.Created, "starts today");

        (await ReadAsync(yard, "dipCm=50")).Should().Be((1000m, 3));
        (await ReadAsync(yard, $"dipCm=50&on={Today.AddDays(-1):yyyy-MM-dd}")).Should().Be((500m, 1));
        (await ReadAsync(yard, $"dipCm=50&on={Today.AddDays(5):yyyy-MM-dd}")).Should().Be((1500m, 2));
        var list = (await Json(await yard.Admin.GetAsync(tables))).GetProperty("items").EnumerateArray().ToList();
        list.Select(v => v.GetProperty("number").GetInt32()).Should().Equal(1, 2, 3);
        list.Where(v => v.GetProperty("inForce").GetBoolean()).Should().ContainSingle().Which.GetProperty("number").GetInt32().Should().Be(3);
        (await Json(await yard.Admin.GetAsync($"{yard.Storage}/calibration"))).GetProperty("number").GetInt32().Should().Be(3);

        (await Code(await yard.Admin.GetAsync($"{yard.Storage}/litres?dipCm=101"))).Should().Be("fuel.dip_out_of_range");
        (await Code(await yard.Admin.GetAsync($"{yard.Storage}/litres"))).Should().Be("fuel.dip_missing");
        (await Code(await yard.Admin.PostAsync(tables, new { csv = "0;0\nx;1" }))).Should().Be("fuel.calibration_csv_line");
    }

    [Fact]
    public async Task A_table_is_added_by_the_administrator_only_never_changed_and_not_to_an_archived_storage()
    {
        var yard = await YardAsync();
        var tables = $"{yard.Storage}/calibrations";
        var table = new { csv = "0;0\n100;1000" };
        host.SiteOf[FuelHost.SiteManager] = yard.Site;
        var manager = new Person(host.Client, TestTokens.ForTenant(yard.Tenant, FuelHost.SiteManager));

        (await manager.PostAsync(tables, table)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await yard.Admin.PostAsync(tables, table)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await manager.GetAsync(tables)).StatusCode.Should().Be(HttpStatusCode.OK);

        var change = async () => await ExecuteAsync($"UPDATE fuel.calibrations SET number = 9 WHERE tenant_id = '{yard.Tenant}'");
        (await change.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Contain("append-only");

        (await yard.Admin.PostAsync($"{yard.Storage}/archive")).EnsureSuccessStatusCode();
        (await Code(await yard.Admin.PostAsync(tables, table))).Should().Be("fuel.storage_archived");
    }

    /// <summary>The P3.0 golden month's tables, imported as a spreadsheet saves them, read its daily dips to the litre.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("TestCase", "TC-P3-FUEL-003")]
    public async Task The_golden_months_tables_imported_from_CSV_read_its_dips(bool french)
    {
        var path = Path.Combine(PostgresServer.RepositoryRoot(), "tests", "vectors", "fuel-golden-month.json");
        using var month = JsonDocument.Parse(await File.ReadAllTextAsync(path, Ct));
        var yard = await YardAsync();
        var storages = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var tank in month.RootElement.GetProperty("storages").EnumerateArray())
        {
            var storage = await StorageAsync(yard.Admin, yard.Site);
            var lines = tank.GetProperty("calibration").EnumerateArray()
                .Select(p => french ? $"{p[0].GetString()!.Replace('.', ',')};{p[1].GetString()!.Replace('.', ',')}" : $"{p[0].GetString()},{p[1].GetString()}");
            var added = await yard.Admin.PostAsync($"{storage}/calibrations", new { effectiveFrom = month.RootElement.GetProperty("start").GetString(), csv = string.Join("\r\n", lines) });
            added.StatusCode.Should().Be(HttpStatusCode.Created);
            storages[tank.GetProperty("id").GetString()!] = storage;
        }

        var closings = month.RootElement.GetProperty("golden").GetProperty("days").EnumerateArray()
            .ToDictionary(d => $"{d.GetProperty("storage_id").GetString()} {d.GetProperty("day").GetString()}", d => Number(d.GetProperty("closing")));
        var read = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var dip in month.RootElement.GetProperty("dips").EnumerateArray())
        {
            var (tank, day) = (dip.GetProperty("storage_id").GetString()!, dip.GetProperty("at").GetString()![..10]);
            var answer = await Json(await yard.Admin.GetAsync($"{storages[tank]}/litres?dipCm={dip.GetProperty("dip_cm").GetString()}&on={day}"));
            read[$"{tank} {day}"] = answer.GetProperty("litres").GetDecimal();
        }

        read.Should().HaveCount(closings.Count).And.BeEquivalentTo(closings);
    }

    private static decimal Number(JsonElement text) => decimal.Parse(text.GetString()!, CultureInfo.InvariantCulture);

    private static async Task<(decimal Litres, int Version)> ReadAsync(Yard yard, Route query)
    {
        var reading = await Json(await yard.Admin.GetAsync($"{yard.Storage}/litres?{query.Path}"));
        return (reading.GetProperty("litres").GetDecimal(), reading.GetProperty("calibrationNumber").GetInt32());
    }

    private static async Task<string> StorageAsync(Person admin, Guid site)
    {
        var response = await admin.PostAsync("/api/v1/fuel/storages", new
        {
            siteId = site,
            code = $"T{Guid.NewGuid():N}"[..12],
            kind = "tank",
            product = "diesel",
            name = "Cuve",
            capacityLitres = 50000m,
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return $"/api/v1/fuel/storages/{(await Json(response)).GetProperty("id").GetGuid()}";
    }

    /// <summary>A company with a site (on UTC) and one tank on it.</summary>
    private async Task<Yard> YardAsync()
    {
        var slug = $"c-{Guid.NewGuid():N}"[..20];
        var platform = new Person(host.Client, TestTokens.ForPlatformOperator());
        var tenant = (await Json(await platform.PostAsync("/api/v1/tenancy/tenants", new { slug, name = slug }))).GetProperty("id").GetGuid();
        var admin = new Person(host.Client, TestTokens.ForTenant(tenant));
        var created = await admin.PostAsync("/api/v1/organization/sites", new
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
        var site = (await Json(created)).GetProperty("id").GetGuid();
        return new Yard(admin, await StorageAsync(admin, site)) { Tenant = tenant, Site = site };
    }

    private static async Task<string> Code(HttpResponseMessage response) => (await Json(response)).GetProperty("code").GetString()!;

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private sealed record Yard(Person Admin, string Storage)
    {
        public Guid Tenant { get; init; }

        public Guid Site { get; init; }
    }
}
