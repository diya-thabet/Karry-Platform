using System.Diagnostics;
using System.Globalization;
using System.Net;
using Karry.Modules.Fuel.Domain;
using Npgsql;

namespace Karry.Modules.Fuel.Tests;

/// <summary>The fuel dashboard of a site (US-P3-FUEL-08): its figures from the refuels, in time for a year of them.</summary>
[Trait("Story", "US-P3-FUEL-08")]
public sealed class FuelDashboardTests(FuelHost host) : IClassFixture<FuelHost>
{
    private const int Machines = 25;

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Dashboard(Guid site, DateOnly from, DateOnly to) =>
        string.Create(CultureInfo.InvariantCulture, $"/api/v1/fuel/dashboard?siteId={site}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}");

    private static async Task<Guid> SiteOfStorageAsync(FuelYard yard) =>
        (await FuelYard.Json(await yard.Admin.GetAsync(yard.Storage))).GetProperty("siteId").GetGuid();

    /// <summary>
    /// One refuel a day of each machine over <paramref name="days"/> days, 10 hours and 200 L each, except that the first
    /// machine's refuel of yesterday is 300 L. Inserted directly: a year of signed uploads would be a test of its own.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> SeedAsync(FuelYard yard, Guid site, int days, int count = Machines)
    {
        var machines = Enumerable.Range(0, count).Select(_ => host.Assets.Add(site, 400m)).ToList();
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        for (var m = 0; m < machines.Count; m++)
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO fuel.dispenses (id, tenant_id, storage_id, site_id, asset_id, litres, totalizer_before, totalizer_after, meter_id, meter_reading, at,
                    totalizer_before_photo, totalizer_after_photo, flags, signer_id, receiver_id, device_id, envelope_id, receiver_envelope_id, command_id, record_hash, received_at)
                SELECT gen_random_uuid(), @tenant, @storage, @site, @asset, CASE WHEN @theft AND n = 1 THEN 300 ELSE 200 END, 0, 0, @meter, 100000 - 10 * n,
                    now() - make_interval(days => n), 'a', 'b', '[]', gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(),
                    gen_random_uuid(), 'h', now()
                FROM generate_series(1, @days) AS n
                """, connection);
            command.Parameters.AddWithValue("tenant", yard.Tenant);
            command.Parameters.AddWithValue("storage", yard.StorageId);
            command.Parameters.AddWithValue("site", site);
            command.Parameters.AddWithValue("asset", machines[m]);
            command.Parameters.AddWithValue("meter", Guid.CreateVersion7());
            command.Parameters.AddWithValue("theft", m == 0);
            command.Parameters.AddWithValue("days", days);
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        return machines;
    }

    /// <summary>A dip of the tank at the last second of a day, in litres.</summary>
    private async Task DipAsync(FuelYard yard, Guid site, DateOnly day, decimal litres)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("""
            INSERT INTO fuel.dips (id, tenant_id, storage_id, site_id, dip_mm, at, photo, litres, flags, signer_id, device_id, envelope_id, command_id, record_hash, received_at)
            VALUES (gen_random_uuid(), @tenant, @storage, @site, 1000, @at, 'a', @litres, '[]', gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'h', now())
            """, connection);
        command.Parameters.AddWithValue("tenant", yard.Tenant);
        command.Parameters.AddWithValue("storage", yard.StorageId);
        command.Parameters.AddWithValue("site", site);
        command.Parameters.AddWithValue("at", new DateTimeOffset(day.ToDateTime(new TimeOnly(23, 59, 59)), TimeSpan.Zero));
        command.Parameters.AddWithValue("litres", litres);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>The last day of the month that ended <paramref name="ago"/> months before this one.</summary>
    private static DateOnly MonthEnd(int ago) => new DateOnly(Today.Year, Today.Month, 1).AddMonths(-ago).AddDays(-1);

    [Fact]
    public async Task Each_month_of_a_tank_opens_on_the_dip_that_closed_the_one_before()
    {
        var yard = await FuelYard.CreateAsync(host);
        var site = await SiteOfStorageAsync(yard);
        await SeedAsync(yard, site, 100, count: 1);
        var (before, first, second) = (MonthEnd(2), MonthEnd(1), MonthEnd(0));
        var (inFirst, inSecond) = (200m * (first.DayNumber - before.DayNumber), 200m * (second.DayNumber - first.DayNumber));
        // Yesterday's refuel of this machine is 300 L, which falls in these months only on the first day of a month.
        var extra = Today.AddDays(-1) <= second ? 100m : 0m;
        await DipAsync(yard, site, before, 20_000m);
        await DipAsync(yard, site, first, 20_000m - inFirst - 30m);
        await DipAsync(yard, site, second, 20_000m - inFirst - 30m - inSecond - extra);

        var found = await FuelYard.Json(await yard.Admin.GetAsync(Dashboard(site, before.AddDays(1), second)));

        found.GetProperty("tanks").EnumerateArray()
            .Select(t => (t.GetProperty("status").GetString(), t.GetProperty("variance").GetDecimal(), t.GetProperty("exceeds").GetBoolean()))
            .Should().Equal(("reconciled", 30m, false), ("reconciled", 0m, false));
    }

    [Fact]
    public async Task The_dashboard_adds_up_the_site_and_ranks_the_litres_above_the_usual()
    {
        var yard = await FuelYard.CreateAsync(host);
        var site = await SiteOfStorageAsync(yard);
        var machines = await SeedAsync(yard, site, 40);

        var found = await FuelYard.Json(await yard.Admin.GetAsync(Dashboard(site, Today.AddDays(-10), Today)));

        var consumption = found.GetProperty("consumption");
        var top = consumption.GetProperty("topDeviations")[0];
        (top.GetProperty("assetId").GetGuid(), top.GetProperty("excessLitres").GetDecimal(), top.GetProperty("anomaly").GetBoolean()).Should().Be((machines[0], 100m, true));
        consumption.GetProperty("intervals").GetArrayLength().Should().Be(10 * Machines, "one interval a day for each machine over the ten days before today");
        consumption.GetProperty("heat").GetArrayLength().Should().Be(10 * Machines);
        consumption.GetProperty("months").EnumerateArray().Sum(m => m.GetProperty("litres").GetDecimal()).Should().Be((10 * Machines * 200m) + 100m);
        var rate = consumption.GetProperty("rates")[0];
        (rate.GetProperty("assetType").GetString(), rate.GetProperty("meterKind").GetString(), rate.GetProperty("rate").GetDecimal()).Should().Be(("excavator", "hours", 20.04m));
        found.GetProperty("tanks").EnumerateArray().Should().OnlyContain(t => t.GetProperty("status").GetString() == "no_opening", "nothing measured the tank");
    }

    [Fact]
    [Trait("Category", "Timing")]
    public async Task A_year_of_one_site_is_answered_in_under_two_seconds()
    {
        var yard = await FuelYard.CreateAsync(host);
        var site = await SiteOfStorageAsync(yard);
        await SeedAsync(yard, site, 545);
        for (var ago = 0; ago <= 18; ago++)
        {
            await DipAsync(yard, site, MonthEnd(ago), 20_000m);
        }

        var url = Dashboard(site, Today.AddDays(-365), Today);
        await yard.Admin.GetAsync(url);
        var watch = Stopwatch.StartNew();

        var response = await yard.Admin.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        watch.Stop();
        TestContext.Current.TestOutputHelper?.WriteLine($"{watch.ElapsedMilliseconds} ms, {body.Length / 1024} KiB");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Beyond_the_most_points_every_anomaly_stays_and_the_oldest_others_go()
    {
        var meter = Guid.CreateVersion7();
        var asset = Guid.CreateVersion7();
        var start = new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
        var refuels = Enumerable.Range(0, FuelBoard.MostPoints + 21)
            .Select(i => new Refuel { Id = Guid.CreateVersion7(), AssetId = asset, AssetType = "excavator", At = start.AddHours(i), Litres = i == 12 ? 400m : 200m, MeterId = meter, MeterReading = 10m * i })
            .ToList();
        var limits = new AnomalyLimits { Deviation = 0.18m, EstimatedDeviation = 0.30m, Score = 3.5m, MinimumSamples = 8 };
        var judged = Consumption.Assess(refuels, limits).ToDictionary(i => i.Interval.Current.Id);

        var board = FuelBoard.Of([.. refuels.Select(r => new BoardRefuel
        {
            Day = DateOnly.FromDateTime(r.At.UtcDateTime), Refuel = r, StorageId = asset, AssetCode = "PEL-01", MeterKind = "hours",
            Judged = judged.GetValueOrDefault(r.Id), PreviousStorageId = asset,
        })]);

        (board.IntervalCount, board.Intervals.Count).Should().Be((FuelBoard.MostPoints + 20, FuelBoard.MostPoints));
        board.Intervals[0].Anomaly.Should().BeTrue("the theft of the first day is older than every point dropped, and stays");
        board.Intervals.Should().BeInAscendingOrder(p => p.At);
    }

    [Fact]
    public void An_estimated_interval_is_a_point_but_never_ranked_among_the_deviations()
    {
        var (meter, asset) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var start = new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
        var refuels = Enumerable.Range(0, 12)
            .Select(i => new Refuel { Id = Guid.CreateVersion7(), AssetId = asset, AssetType = "excavator", At = start.AddDays(i), Litres = i == 11 ? 400m : 200m, MeterId = meter, MeterReading = 10m * i })
            .ToList();
        var limits = new AnomalyLimits { Deviation = 0.18m, EstimatedDeviation = 0.30m, Score = 3.5m, MinimumSamples = 8 };
        var outage = new MeterOutage { MeterId = meter, From = refuels[^2].At.AddHours(1), To = refuels[^2].At.AddHours(2) };
        var judged = Consumption.Assess(refuels, limits, [outage]).ToDictionary(i => i.Interval.Current.Id);

        var board = FuelBoard.Of([.. refuels.Select(r => new BoardRefuel
        {
            Day = DateOnly.FromDateTime(r.At.UtcDateTime), Refuel = r, StorageId = asset, AssetCode = "PEL-01", MeterKind = "hours",
            Judged = judged.GetValueOrDefault(r.Id), PreviousStorageId = asset,
        })]);

        var last = board.Intervals[^1];
        (last.Estimated, last.ExcessLitres).Should().Be((true, 200m));
        board.TopDeviations.Should().BeEmpty();
    }

    [Fact]
    public async Task A_period_over_a_year_and_a_site_of_another_company_are_refused()
    {
        var (yard, other) = (await FuelYard.CreateAsync(host), await FuelYard.CreateAsync(host));
        var site = await SiteOfStorageAsync(yard);

        var long_ = await yard.Admin.GetAsync(Dashboard(site, Today.AddDays(-400), Today));
        var foreign = await other.Admin.GetAsync(Dashboard(site, Today.AddDays(-10), Today));

        (long_.StatusCode, foreign.StatusCode).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.NotFound));
    }
}
