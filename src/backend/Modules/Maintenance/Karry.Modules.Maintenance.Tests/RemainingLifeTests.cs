using CsCheck;
using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>Remaining useful life (engine §10.5): the worked examples, then what must hold for any figures.</summary>
[Trait("Story", "US-P4-MNT-04")]
public sealed class RemainingLifeTests
{
    private const decimal Severity = 1.5m;

    private static RatedUse Hours(decimal used, decimal? perDay = 10m) =>
        new() { Unit = "hours", Rating = 1_200m, Used = used, Rate = new DailyRate { PerDay = perDay, Days = 30 } };

    private static RatedUse Tonnes => new() { Unit = "tonnes", Rating = 300_000m, Used = 240_000m, Rate = new DailyRate { PerDay = 2_500m, Days = 30 } };

    [Fact]
    public void GE_10_a_jaw_liner_with_300_hours_left_at_ten_a_day_in_hard_rock_has_20_days()
    {
        var life = RemainingLife.Of([Hours(900m)], Severity);

        life.Limiting!.Days.Should().Be(20);
        life.Limiting.Input.Unit.Should().Be("hours");
        life.Limiting.Severity.Should().Be(Severity);
    }

    [Fact]
    public void GE_11_the_rating_that_runs_out_first_is_the_one_reported()
    {
        var life = RemainingLife.Of([Hours(900m), Tonnes], Severity);

        life.Limiting!.Input.Unit.Should().Be("tonnes");
        life.Limiting.Days.Should().Be(16);
    }

    [Fact]
    public void Days_on_the_calendar_need_no_history_and_the_material_does_not_wear_them()
    {
        var life = RemainingLife.Of([new RatedUse { Unit = "days", Rating = 365m, Used = 100m }], Severity);

        life.Limiting!.Days.Should().Be(265);
        life.Limiting.Severity.Should().Be(1m);
    }

    [Theory]
    [InlineData(1_200, null, 0, "overdue")]
    [InlineData(1_300, 10.0, 0, "overdue")]
    [InlineData(900, null, null, "not_enough_data")]
    [InlineData(900, 0.0, null, "no_usage")]
    public void A_rating_without_a_figure_says_why(int used, double? perDay, int? days, string why)
    {
        var only = RemainingLife.Of([Hours(used, (decimal?)perDay)]).Estimates.Should().ContainSingle().Which;

        only.Days.Should().Be(days);
        only.Why.Should().Be(why);
    }

    [Fact]
    public void What_was_used_being_unknown_gives_its_reason_and_the_other_ratings_still_count()
    {
        var unread = new RatedUse { Unit = "km", Rating = 1_000m, Unknown = LifeReasons.MeterFailed };

        var life = RemainingLife.Of([unread, Hours(900m)]);

        life.Estimates[0].Why.Should().Be("meter_failed");
        life.Limiting!.Days.Should().Be(30);
        RemainingLife.Of([unread]).Limiting.Should().BeNull();
    }

    [Fact]
    public void The_daily_use_leaves_out_the_highest_and_lowest_tenth_of_the_last_30_days()
    {
        // Ten days, one of them idle and one a double shift: both are left out.
        var rate = DailyRate.Of([0m, 8m, 8m, 8m, 8m, 10m, 10m, 10m, 10m, 40m]);
        var old = Enumerable.Repeat(100m, 5).Concat(Enumerable.Repeat(6m, 30)).ToList();

        rate.PerDay.Should().Be(9m);
        rate.Days.Should().Be(10);
        DailyRate.Of(old).Should().Be(new DailyRate { PerDay = 6m, Days = 30 });
    }

    [Fact]
    public void Fewer_than_seven_days_of_work_say_nothing()
    {
        var rate = DailyRate.Of([8m, 8m, 8m, 8m, 8m, 8m]);

        rate.PerDay.Should().BeNull();
        rate.Days.Should().Be(6);
    }

    [Fact]
    public void More_use_never_leaves_more_life()
    {
        Gen.Select(Gen.Int[0, 2_000], Gen.Int[0, 2_000], Gen.Int[1, 24], Gen.Int[5, 30]).Sample((used, more, perDay, severity) =>
        {
            var before = RemainingLife.Of([Hours(used, perDay)], severity / 10m).Limiting!.Days;
            var after = RemainingLife.Of([Hours(used + more, perDay)], severity / 10m).Limiting!.Days;
            after.Should().BeLessThanOrEqualTo(before!.Value);
            after.Should().BeGreaterThanOrEqualTo(0);
        });
    }

    [Fact]
    public void The_daily_use_stays_between_the_least_and_the_most_worked_day()
    {
        Gen.Int[0, 24].List[DailyRate.FewestDays, 60].Sample(days =>
        {
            var usage = days.ConvertAll(d => (decimal)d);
            var latest = usage.TakeLast(DailyRate.Window).ToList();
            DailyRate.Of(usage).PerDay!.Value.Should().BeInRange(latest.Min(), latest.Max());
        });
    }
}
