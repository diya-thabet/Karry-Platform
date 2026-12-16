using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>US-P4-ANA-01 AC1: the history of a part's use.</summary>
[Trait("Story", "US-P4-ANA-01")]
public sealed class TrajectoryTests
{
    private static readonly DateOnly Fitted = new(2026, 12, 1);

    private static TrajectoryInput Input(decimal used, params (int Day, decimal Amount)[] work) => new()
    {
        Installed = Fitted,
        Today = Fitted.AddDays(10),
        Used = used,
        Work = [.. work.Select(w => new DayAmount(Fitted.AddDays(w.Day), w.Amount))],
    };

    [Fact]
    public void The_line_starts_at_the_fitting_and_ends_at_todays_figure_whatever_the_days_add_up_to()
    {
        var points = Trajectory.Of(Input(100m, (1, 10m), (2, 20m), (5, 30m)));

        points.Select(p => p.Used).Should().Equal(0m, 50m, 70m, 100m, 100m);
        points[0].Day.Should().Be(Fitted);
        points[^1].Day.Should().Be(Fitted.AddDays(10));
        points.Should().NotContain(p => p.Estimated);
    }

    [Fact]
    public void Days_that_add_up_to_more_than_the_meter_never_take_the_line_below_nothing() =>
        Trajectory.Of(Input(30m, (1, 25m), (2, 25m), (3, 25m))).Select(p => p.Used).Should().Equal(0m, 0m, 5m, 30m, 30m);

    [Fact]
    public void A_stretch_nobody_measured_is_marked()
    {
        Trajectory.Of(Input(40m, (6, 10m))).Select(p => p.Estimated).Should().Equal(false, true, false);
        Trajectory.Of(Input(40m)).Select(p => p.Estimated).Should().Equal(false, true);
        Trajectory.Of(Input(40m, (1, 10m)) with { TodayEstimated = true })[^1].Estimated.Should().BeTrue();
        Trajectory.Of(Input(40m, (1, 10m)) with { FittingEstimated = true }).Should().OnlyContain(p => p.Estimated);
    }

    [Fact]
    public void A_part_fitted_today_is_one_point() =>
        Trajectory.Of(Input(0m) with { Today = Fitted }).Should().ContainSingle();
}
