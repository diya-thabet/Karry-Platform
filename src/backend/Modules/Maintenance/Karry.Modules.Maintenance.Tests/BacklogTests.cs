using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>US-P4-ANA-02 AC1: the work waiting, by age.</summary>
[Trait("Story", "US-P4-ANA-02")]
public sealed class BacklogTests
{
    private static readonly int[] Days = [0, 7, 8, 30, 31, 400];

    [Fact]
    public void Ages_fall_in_three_groups_with_the_limits_in_the_younger_one()
    {
        var now = new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);

        var backlog = Backlog.Of(Days.Select(days => now.AddDays(-days)), now);

        backlog.Should().Be(new Backlog(2, 2, 2));
    }
}
