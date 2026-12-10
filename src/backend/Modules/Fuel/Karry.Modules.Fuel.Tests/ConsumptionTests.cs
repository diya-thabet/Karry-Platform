using System.Globalization;
using System.Text.Json;
using Karry.Modules.Fuel.Domain;
using Karry.Testing;

namespace Karry.Modules.Fuel.Tests;

/// <summary>Consumption intervals, baselines and anomalies (US-P3-FUEL-06 and 07, ADR-0047) against the oracle's answers.</summary>
[Trait("Story", "US-P3-FUEL-07")]
public sealed class ConsumptionTests
{
    private static readonly AnomalyLimits Limits = new() { Deviation = 0.18m, EstimatedDeviation = 0.30m, Score = 3.5m, MinimumSamples = 8 };

    private static readonly DateTimeOffset Start = new(2026, 11, 2, 15, 0, 0, TimeSpan.Zero);

    /// <summary>One machine refuelled daily, 10 hours of work between two refuels; each value is that interval's litres.</summary>
    private static List<Refuel> Machine(Guid asset, params decimal[] litres)
    {
        var meter = Guid.CreateVersion7();
        return [.. litres.Prepend(100m).Select((l, day) => new Refuel
        {
            Id = Guid.CreateVersion7(), AssetId = asset, AssetType = "excavator", At = Start.AddDays(day), Litres = l, MeterId = meter, MeterReading = 1000m + (day * 10),
        })];
    }

    private static decimal[] Steady(int count) => [.. Enumerable.Range(0, count).Select(i => 200m + (i % 3))];

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-004")]
    public void With_too_few_intervals_of_its_own_a_machine_is_compared_with_its_type_and_with_nothing_when_that_is_new_too()
    {
        var (old, young) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var alone = Consumption.Assess(Machine(old, Steady(8)), Limits);
        alone.Should().OnlyContain(a => a.Baseline == null && !a.IsAnomaly, "the first eight intervals of a company have nothing to be compared with");

        var later = Machine(young, 200m).Select(r => r with { At = r.At.AddDays(30) });
        var both = Consumption.Assess([.. Machine(old, Steady(8)), .. later], Limits);

        var first = both.Single(a => a.Interval.Current.AssetId == young);
        (first.Baseline!.Source, first.IsAnomaly).Should().Be(("type", false), "20 L/h is what excavators burn here");
    }

    [Theory]
    [Trait("TestCase", "TC-P3-FUEL-005")]
    [Trait("TestCase", "TC-P3-FUEL-006")]
    [InlineData(251, true)]
    [InlineData(220, false)]
    [InlineData(180, false)]
    [InlineData(100, false)]
    public void Only_a_rate_well_above_the_machines_own_is_an_anomaly(int litres, bool anomaly)
    {
        var judged = Consumption.Assess(Machine(Guid.CreateVersion7(), [.. Steady(10), litres]), Limits)[^1];

        (judged.Baseline!.Source, judged.IsAnomaly).Should().Be(("asset", anomaly), "25 % more is the seeded theft; 10 % either way is a normal day, and less fuel is no theft");
    }

    [Fact]
    public void A_refuel_without_a_reading_or_after_a_meter_change_gives_no_rate_and_does_not_enter_the_history()
    {
        var refuels = Machine(Guid.CreateVersion7(), 200m, 200m, 200m);
        refuels[1] = refuels[1] with { MeterReading = null };
        refuels[3] = refuels[3] with { MeterId = Guid.CreateVersion7() };

        var rates = Consumption.Assess(refuels, Limits).Select(a => a.Interval.Rate);

        rates.Should().Equal(new decimal?[] { null, null, null });
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-007")]
    public void While_a_meter_is_failed_the_interval_is_an_estimate_judged_with_the_looser_limit_and_left_out_of_the_baseline()
    {
        var refuels = Machine(Guid.CreateVersion7(), [.. Steady(10), 251m, 200m]);
        var meter = refuels[0].MeterId!.Value;
        var broken = refuels[^2].At.AddHours(-1);
        var outages = MeterOutage.Of(meter, [("repaired", broken.AddMinutes(30)), ("failed", broken), ("replaced", broken.AddDays(-30))]);

        var judged = Consumption.Assess(refuels, Limits, outages);

        (judged[^2].Interval.Estimated, judged[^2].IsAnomaly).Should().Be((true, false), "25 % more is within the 30 % allowed to an estimate");
        judged[^1].Interval.Estimated.Should().BeFalse("the meter was repaired before this interval began");
        judged[^1].Baseline!.Samples.Should().Be(10, "the estimate did not enter the history");
        MeterOutage.Of(meter, [("failed", broken)])[0].Overlaps(broken.AddDays(9), broken.AddDays(10)).Should().BeTrue("still failed");
    }

    [Fact]
    [Trait("Story", "US-P3-FUEL-06")]
    public void Totals_add_up_by_week_from_Monday_or_by_month_and_never_mix_hours_with_kilometres()
    {
        var loader = new FuelUse
        {
            Day = new DateOnly(2026, 11, 2),
            AssetId = Guid.CreateVersion7(),
            AssetType = "loader",
            SiteId = Guid.CreateVersion7(),
            Litres = 100m,
            Usage = 5m,
            MeterKind = "hours",
        };
        var truck = loader with { AssetId = Guid.CreateVersion7(), AssetType = "haul_truck", Litres = 300m, Usage = 400m, MeterKind = "km" };
        FuelUse[] uses =
        [
            loader,
            loader with { Day = new DateOnly(2026, 11, 8), Litres = 120m, Usage = 6m },
            loader with { Day = new DateOnly(2026, 11, 9), Litres = 90m, Usage = null },
            truck with { Day = new DateOnly(2026, 11, 8) },
        ];

        var weeks = ConsumptionTotals.Of(uses, TotalPeriod.Week, TotalGroup.Site);
        var month = ConsumptionTotals.Of(uses, TotalPeriod.Month, TotalGroup.Type);

        weeks.Select(t => (t.From.Day, t.Litres, t.Refuels, t.Hours, t.Kilometres)).Should().Equal((2, 520m, 3, 11m, 400m), (9, 90m, 1, 0m, 0m));
        month.Select(t => (t.From.Day, t.Key, t.Litres)).Should().Equal((1, "haul_truck", 300m), (1, "loader", 310m));
    }

    [Fact]
    public void The_order_the_refuels_arrive_in_changes_nothing_and_scaling_every_litre_scales_every_rate()
    {
        var shuffler = new Random(20261210);
        var refuels = Machine(Guid.CreateVersion7(), [.. Enumerable.Range(0, 40).Select(_ => (decimal)shuffler.Next(150, 300))]);
        var inOrder = Consumption.Assess(refuels, Limits);

        var shuffled = Consumption.Assess(refuels.OrderBy(_ => shuffler.Next()), Limits);
        var doubled = Consumption.Assess(refuels.Select(r => r with { Litres = r.Litres * 2 }), Limits);

        shuffled.Select(Answer).Should().Equal(inOrder.Select(Answer));
        doubled.Select(a => a.Interval.Rate).Should().Equal(inOrder.Select(a => a.Interval.Rate * 2));
        doubled.Select(a => a.IsAnomaly).Should().Equal(inOrder.Select(a => a.IsAnomaly), "the share above normal and the score do not depend on the unit");
    }

    [Fact]
    public void A_year_of_a_busy_site_is_judged_well_within_the_budget()
    {
        var site = Enumerable.Range(0, 60).SelectMany(_ => Machine(Guid.CreateVersion7(), Steady(365))).ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var judged = Consumption.Assess(site, Limits);

        judged.Should().HaveCount(60 * 365);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30), "P3.11: twelve months of a site in under 30 s (the engine's share of it)");
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-008")]
    public void The_generated_month_has_the_oracles_intervals_baselines_and_anomalies()
    {
        using var vector = JsonDocument.Parse(File.ReadAllText(Path.Combine(PostgresServer.RepositoryRoot(), "tests", "vectors", "fuel-golden-month.json")));
        var month = vector.RootElement;
        var types = month.GetProperty("assets").EnumerateArray().ToDictionary(a => a.GetProperty("id").GetGuid(), a => a.GetProperty("type").GetString()!);
        var meters = types.Keys.ToDictionary(id => id, _ => Guid.CreateVersion7());
        var refuels = month.GetProperty("dispenses").EnumerateArray().Select(d => new Refuel
        {
            Id = d.GetProperty("id").GetGuid(),
            AssetId = d.GetProperty("asset_id").GetGuid(),
            AssetType = types[d.GetProperty("asset_id").GetGuid()],
            At = d.GetProperty("at").GetDateTimeOffset(),
            Litres = Number(d, "litres"),
            MeterId = meters[d.GetProperty("asset_id").GetGuid()],
            MeterReading = Number(d, "meter"),
        });

        var assessed = Consumption.Assess(refuels, Limits).ToDictionary(a => a.Interval.Current.Id);

        var golden = month.GetProperty("golden").GetProperty("intervals").EnumerateArray().ToList();
        assessed.Should().HaveCount(golden.Count);
        foreach (var expected in golden)
        {
            var actual = assessed[expected.GetProperty("dispense_id").GetGuid()];
            Answer(actual).Should().Be(Answer(expected), "interval {0}", expected.GetProperty("dispense_id"));
        }

        assessed.Values.Count(a => a.IsAnomaly).Should().BePositive("the month seeds a machine that burns 25 % more");
    }

    private static decimal Number(JsonElement item, string name) => decimal.Parse(item.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);

    private static string Rounded(decimal? value) => value is { } v ? Math.Round(v, 3, MidpointRounding.ToEven).ToString("0.000", CultureInfo.InvariantCulture) : "-";

    private static string Answer(IntervalAssessment a) =>
        $"{Rounded(a.Interval.Rate)} {a.Baseline?.Source ?? "-"} {Rounded(a.Baseline?.Median)} {Rounded(a.Baseline?.Mad)} {a.Baseline?.Samples ?? 0} {a.IsAnomaly}";

    private static string Answer(JsonElement expected)
    {
        var rate = expected.GetProperty("rate").ValueKind == JsonValueKind.Null ? "-" : expected.GetProperty("rate").GetString();
        var anomaly = expected.GetProperty("anomaly").GetBoolean();
        var baseline = expected.GetProperty("baseline");
        return baseline.ValueKind == JsonValueKind.Null
            ? $"{rate} - - - 0 {anomaly}"
            : $"{rate} {baseline.GetProperty("source").GetString()} {baseline.GetProperty("median").GetString()} {baseline.GetProperty("mad").GetString()} {baseline.GetProperty("samples").GetInt32()} {anomaly}";
    }
}
