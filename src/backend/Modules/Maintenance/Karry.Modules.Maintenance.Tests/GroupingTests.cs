using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>TC-P4-MNT-012, US-P4-MNT-14 AC1-AC2: the grouping rule grp-1.</summary>
[Trait("Story", "US-P4-MNT-14")]
public sealed class GroupingTests
{
    private static StopItem Due(int days, int? life = 100, int? minutes = 60) => new(Guid.CreateVersion7(), days, life, minutes);

    private static int[] StopDays(params int[] due) => [.. Grouping.Of(due.Select(d => Due(d)), 5).Select(s => s.InDays)];

    [Fact]
    public void Three_things_due_within_four_days_are_one_stop_that_says_what_it_gives_up()
    {
        var stop = Grouping.Of([Due(12, life: 100), Due(10, life: 200, minutes: null), Due(14, life: null, minutes: 30)], 5).Should().ContainSingle().Which;

        stop.InDays.Should().Be(10);
        stop.StopsSaved.Should().Be(2);
        stop.Items.Select(i => i.DaysEarly).Should().Equal(0, 2, 4);
        stop.Items.Select(i => i.SacrificedPercent).Should().Equal(0m, 2m, null);
        stop.KnownMinutes.Should().Be(90);
        stop.ItemsOfUnknownDuration.Should().Be(1);
    }

    [Fact]
    public void Five_days_apart_is_one_stop_and_six_are_two()
    {
        StopDays(10, 15).Should().Equal(10);
        StopDays(10, 16).Should().Equal(10, 16);
    }

    [Fact]
    public void A_stop_is_counted_from_its_first_item_not_chained_from_the_last() => StopDays(0, 5, 10, 11).Should().Equal(0, 10);

    [Fact]
    public void Overdue_things_are_done_today_and_nothing_means_no_stop()
    {
        StopDays(-30, -1, 3).Should().Equal(0);
        StopDays().Should().BeEmpty();
    }

    [Fact]
    public void No_item_is_ever_done_after_it_is_due_or_earlier_than_the_tolerance()
    {
        int[] due = [3, 4, 9, 9, 17, 22, 23, 40, 41, 46];

        var stops = Grouping.Of(due.Select(d => Due(d)), 5);

        stops.SelectMany(s => s.Items).Should().HaveCount(due.Length).And.OnlyContain(i => i.DaysEarly >= 0 && i.DaysEarly <= 5);
        stops.Select(s => s.InDays).Should().Equal(3, 9, 17, 23, 40, 46);
    }

    [Fact]
    public void A_share_of_life_is_never_more_than_all_of_it() =>
        Grouping.Of([Due(0), Due(5, life: 2)], 5).Single().Items[1].SacrificedPercent.Should().Be(100m);
}
