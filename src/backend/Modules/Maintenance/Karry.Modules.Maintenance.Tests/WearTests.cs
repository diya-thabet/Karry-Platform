using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>What a fitted part has used up when its meter has failed (MNT-05, engine §10.5).</summary>
[Trait("Story", "US-P4-MNT-05")]
public sealed class WearTests
{
    private static readonly Guid Meter = Guid.CreateVersion7();

    private static readonly DateTimeOffset Fitted = new(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly FailedOn = DateOnly.FromDateTime(Fitted.UtcDateTime).AddDays(90);

    private static readonly FittedPart Liner = new()
    {
        AssetId = Guid.CreateVersion7(),
        ComponentTypeId = Guid.CreateVersion7(),
        PartName = "Jaw liner",
        Position = "Fixed jaw",
        InstalledAt = Fitted,
        Readings = [new MeterReading(Meter, "hours", 0m)],
        RatedLives = [new RatedLife("hours", 1_200m)],
    };

    private static MachineState Failed(decimal? lastValid, int workingDays, decimal? perDay = 10m) => new()
    {
        Now = Fitted.AddDays(120),
        Current = [new MeterReading(Meter, "hours", 900m)],
        Failures = [new MeterFailure(Meter, FailedOn, lastValid) { WorkingDaysAfter = new Dictionary<DateOnly, int> { [FailedOn] = workingDays, [FailedOn.AddDays(20)] = 2 } }],
        Changes = [],
        Rates = new Dictionary<string, DailyRate> { ["hours"] = new() { PerDay = perDay, Days = 30 } },
    };

    [Fact]
    public void GE_13_a_meter_failed_at_900_hours_counts_on_by_the_usual_day_and_says_it_is_an_estimate()
    {
        var use = Wear.Of(Liner, Failed(lastValid: 900m, workingDays: 6)).Should().ContainSingle().Which;

        use.Used.Should().Be(960m);
        use.Estimated.Should().BeTrue();
        RemainingLife.Of([use]).Limiting!.Days.Should().Be(24);
    }

    [Fact]
    public void A_part_fitted_after_the_meter_failed_is_charged_only_from_its_fitting()
    {
        var fresh = Liner with { InstalledAt = Fitted.AddDays(110), Readings = [new MeterReading(Meter, "hours", 900m)] };

        var use = Wear.Of(fresh, Failed(lastValid: 900m, workingDays: 14)).Should().ContainSingle().Which;

        use.Used.Should().Be(20m, "two working days of ten hours since it was fitted, not the fourteen since the failure");
        use.Estimated.Should().BeTrue();
        Wear.Of(fresh, Failed(lastValid: null, workingDays: 14))[0].Used.Should().Be(20m, "what the meter showed before does not matter to it");
    }

    [Fact]
    public void Without_working_days_to_count_there_is_no_estimate_rather_than_none_worked()
    {
        var state = Failed(lastValid: 900m, workingDays: 6) with { Failures = [new MeterFailure(Meter, FailedOn, 900m)] };

        Wear.Of(Liner, state)[0].Unknown.Should().Be("meter_failed");
    }

    [Theory]
    [InlineData(null, 10.0)]
    [InlineData(900.0, null)]
    public void Without_a_value_to_start_from_or_a_usual_day_there_is_no_estimate(double? lastValid, double? perDay)
    {
        var use = Wear.Of(Liner, Failed((decimal?)lastValid, workingDays: 6, (decimal?)perDay)).Should().ContainSingle().Which;

        use.Used.Should().BeNull();
        use.Unknown.Should().Be("meter_failed");
    }
}
