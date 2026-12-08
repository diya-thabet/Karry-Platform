using Karry.Modules.Organization.Domain;

namespace Karry.Modules.Organization.Tests;

/// <summary>Whether a site works at an instant, with the margin around its shifts (US-P3-WB-04, RULE-WB-04).</summary>
[Trait("Story", "US-P3-WB-04")]
public sealed class SiteHoursTests
{
    private static readonly DateTimeOffset Six = new(2026, 3, 2, 6, 0, 0, TimeSpan.Zero);

    private static readonly ComputedShift[] Day =
        [new() { Date = new DateOnly(2026, 3, 2), Code = "DAY", Name = "Jour", StartsAt = Six, EndsAt = Six.AddHours(12), TimeZone = "UTC" }];

    [Theory]
    [InlineData(-31, false)]
    [InlineData(-30, true)]
    [InlineData(0, true)]
    [InlineData(749, true)]
    [InlineData(750, false)]
    public void The_margin_widens_the_shift_on_both_sides(int minutesFromStart, bool open) =>
        ShiftCalendar.Covers(Day, Six.AddMinutes(minutesFromStart), TimeSpan.FromMinutes(30)).Should().Be(open);
}
