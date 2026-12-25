using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>What is due, from the interval, the use and the date (US-P4-MNT-07 AC2).</summary>
[Trait("Story", "US-P4-MNT-07")]
public sealed class DueStateTests
{
    private static readonly DateOnly Anchor = new(2026, 12, 1);

    private static readonly PlanInterval Every250Hours = new() { Use = 250m, Unit = PlanInterval.Hours };

    private static Due Of(PlanInterval interval, decimal useSince, int daysLater, string? meter = PlanInterval.Hours) => Due.Of(new DueInput
    {
        Interval = interval,
        MeterKind = meter,
        Anchor = Anchor,
        Today = Anchor.AddDays(daysLater),
        UseSince = useSince,
        Window = DueWindow.Default,
    });

    [Theory]
    [InlineData(100, DueState.Ok)]
    [InlineData(224.9, DueState.Ok)]
    [InlineData(225, DueState.DueSoon)]
    [InlineData(250, DueState.DueSoon)]
    [InlineData(250.1, DueState.Overdue)]
    public void The_use_alone_decides_a_task_that_counts_in_hours(decimal use, DueState expected)
    {
        Of(Every250Hours, use, daysLater: 3).State.Should().Be(expected);
    }

    [Theory]
    [InlineData(20, DueState.Ok)]
    [InlineData(23, DueState.DueSoon)]
    [InlineData(30, DueState.DueSoon)]
    [InlineData(31, DueState.Overdue)]
    public void The_days_alone_decide_a_task_that_counts_in_days(int daysLater, DueState expected)
    {
        Of(new PlanInterval { Days = 30 }, useSince: 10_000m, daysLater).State.Should().Be(expected);
    }

    [Theory]
    [InlineData(7, 0, DueState.Ok)]
    [InlineData(7, 3, DueState.Ok)]
    [InlineData(7, 4, DueState.DueSoon)]
    [InlineData(7, 8, DueState.Overdue)]
    [InlineData(1, 0, DueState.Ok)]
    [InlineData(1, 1, DueState.DueSoon)]
    [InlineData(14, 6, DueState.Ok)]
    [InlineData(14, 7, DueState.DueSoon)]
    public void A_short_interval_is_not_due_again_as_soon_as_it_is_done(int every, int daysLater, DueState expected)
    {
        Of(new PlanInterval { Days = every }, useSince: 0m, daysLater).State.Should().Be(expected);
    }

    [Fact]
    public void Whichever_comes_first_decides_when_both_count()
    {
        var both = new PlanInterval { Use = 250m, Unit = PlanInterval.Hours, Days = 90 };

        Of(both, useSince: 260m, daysLater: 10).State.Should().Be(DueState.Overdue);
        Of(both, useSince: 10m, daysLater: 95).State.Should().Be(DueState.Overdue);
        Of(both, useSince: 10m, daysLater: 10).State.Should().Be(DueState.Ok);
    }

    [Fact]
    public void What_is_left_of_each_part_is_given()
    {
        var left = Of(new PlanInterval { Use = 250m, Unit = PlanInterval.Hours, Days = 90 }, useSince: 100m, daysLater: 40);

        left.UseLeft.Should().Be(150m);
        left.DaysLeft.Should().Be(50);
    }

    [Fact]
    public void A_use_part_in_the_other_unit_does_not_count_and_without_days_the_task_does_not_apply()
    {
        Of(Every250Hours, useSince: 9_999m, daysLater: 3, meter: PlanInterval.Kilometres).State.Should().Be(DueState.NotApplicable);
        Of(Every250Hours, useSince: 9_999m, daysLater: 3, meter: null).State.Should().Be(DueState.NotApplicable);

        var withDays = new PlanInterval { Use = 250m, Unit = PlanInterval.Hours, Days = 30 };
        Of(withDays, useSince: 9_999m, daysLater: 3, meter: PlanInterval.Kilometres).State.Should().Be(DueState.Ok);
    }

    [Fact]
    public void The_window_is_a_share_of_the_interval_and_a_number_of_days()
    {
        var wide = new DueWindow(Days: 0, SharePercent: 40);
        Due.Of(new DueInput { Interval = Every250Hours, MeterKind = PlanInterval.Hours, Anchor = Anchor, Today = Anchor, UseSince = 150m, Window = wide }).State.Should().Be(DueState.DueSoon);
        Due.Of(new DueInput { Interval = Every250Hours, MeterKind = PlanInterval.Hours, Anchor = Anchor, Today = Anchor, UseSince = 149m, Window = wide }).State.Should().Be(DueState.Ok);
    }

    [Fact]
    public void More_use_or_more_days_never_make_a_task_less_due()
    {
        var both = new PlanInterval { Use = 250m, Unit = PlanInterval.Hours, Days = 90 };
        var worst = DueState.NotApplicable;
        for (var step = 0; step <= 60; step++)
        {
            var state = Of(both, useSince: step * 6m, daysLater: step * 2).State;

            ((int)state).Should().BeGreaterThanOrEqualTo((int)worst);
            worst = state;
        }

        worst.Should().Be(DueState.Overdue);
    }

    [Theory]
    [InlineData(0, null, false)]
    [InlineData(250, "hours", true)]
    [InlineData(250, "miles", false)]
    [InlineData(-1, "hours", false)]
    [InlineData(1_000_001, "km", false)]
    public void An_interval_in_use_needs_a_known_unit_and_an_amount_above_zero(double use, string? unit, bool valid)
    {
        new PlanInterval { Use = (decimal)use, Unit = unit }.IsValid().Should().Be(valid);
    }

    [Fact]
    public void An_interval_needs_use_or_days_and_days_in_range()
    {
        new PlanInterval().IsValid().Should().BeFalse();
        new PlanInterval { Days = 0 }.IsValid().Should().BeFalse();
        new PlanInterval { Days = 3651 }.IsValid().Should().BeFalse();
        new PlanInterval { Days = 7 }.IsValid().Should().BeTrue();
    }
}
