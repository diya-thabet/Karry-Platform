using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>What a fitted part has used up when its meter has failed (MNT-05, engine §10.5).</summary>
[Trait("Story", "US-P4-MNT-05")]
public sealed class WearTests
{
    private static readonly Guid Meter = Guid.CreateVersion7();

    private static readonly DateTimeOffset Fitted = new(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);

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
        Failures = [new MeterFailure(Meter, lastValid, workingDays)],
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
