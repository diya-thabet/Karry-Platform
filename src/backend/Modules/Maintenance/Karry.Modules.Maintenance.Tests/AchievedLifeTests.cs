using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>How long a part lasted (US-P4-MNT-03): golden cases and one property.</summary>
[Trait("Story", "US-P4-MNT-03")]
public sealed class AchievedLifeTests
{
    private static readonly Guid Hours = Guid.NewGuid();
    private static readonly DateTimeOffset Fitted = new(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Removed = new(2026, 3, 31, 17, 0, 0, TimeSpan.Zero);

    private static Fitting Span(decimal from, decimal to, params MeterChange[] changes) => new()
    {
        InstalledAt = Fitted,
        RemovedAt = Removed,
        AtInstall = [new MeterReading(Hours, "hours", from)],
        AtRemoval = [new MeterReading(Hours, "hours", to)],
        Changes = changes,
    };

    private static MeterChange Change(string kind, int day, decimal? before = null, decimal? after = null) =>
        new(Hours, kind, new DateTimeOffset(2026, 3, day, 12, 0, 0, TimeSpan.Zero), before, after);

    private static IReadOnlyList<AchievedLife> Of(Fitting span) => AchievedLife.Of(span).Value;

    [Fact]
    public void The_life_is_what_the_meter_ran_and_the_days_on_the_machine() =>
        Of(Span(1_000m, 1_420.5m)).Should().Equal(new AchievedLife("hours", 420.5m, Estimated: false), new AchievedLife("days", 30m, Estimated: false));

    [Fact]
    public void A_replaced_or_reset_meter_adds_what_the_old_one_showed_beyond_the_new_one()
    {
        // 1 000 → 1 200 on the old meter, a new one starting at 10 → 250; then reset at 250 → 0 → 40.
        var span = Span(1_000m, 40m, Change("replaced", 10, before: 1_200m, after: 10m), Change("reset", 20, before: 250m, after: 0m));

        Of(span)[0].Should().Be(new AchievedLife("hours", 200m + 240m + 40m, Estimated: false));
    }

    [Fact]
    public void An_event_counts_after_the_fitting_and_up_to_the_removal()
    {
        var atFitting = new MeterChange(Hours, "replaced", Fitted, 900m, 100m);
        var atRemoval = new MeterChange(Hours, "replaced", Removed, 1_300m, 0m);

        Of(Span(1_000m, 0m, atFitting, atRemoval))[0].Amount.Should().Be(300m);
    }

    [Fact]
    public void A_meter_that_failed_in_between_makes_the_figure_an_estimate()
    {
        var life = Of(Span(1_000m, 1_100m, Change("failed", 5), Change("repaired", 8, after: 1_050m)));

        life[0].Estimated.Should().BeTrue();
        life[1].Estimated.Should().BeFalse("days do not depend on the meter");
    }

    [Fact]
    public void A_reading_that_goes_back_without_an_event_is_refused() =>
        AchievedLife.Of(Span(1_000m, 999m)).Error.Should().Be(AchievedLife.ReadingWentBack);

    [Fact]
    public void Every_meter_read_at_the_fitting_is_read_at_the_removal() =>
        AchievedLife.Of(Span(1m, 2m) with { AtRemoval = [] }).Error.Should().Be(AchievedLife.ReadingMissing);

    [Fact]
    public void However_often_the_meter_is_replaced_the_life_is_the_sum_of_what_each_one_ran()
    {
        var random = new Random(20261214);
        for (var run = 0; run < 200; run++)
        {
            var start = (decimal)random.Next(0, 5_000);
            var reading = start;
            var ran = 0m;
            var changes = new List<MeterChange>();
            for (var day = 2; day < 2 + random.Next(0, 6); day++)
            {
                var more = random.Next(0, 500);
                var next = (decimal)random.Next(0, 100);
                ran += more;
                changes.Add(Change("replaced", day, before: reading + more, after: next));
                reading = next;
            }

            var last = random.Next(0, 500);

            Of(Span(start, reading + last, [.. changes]))[0].Amount.Should().Be(ran + last);
        }
    }
}
