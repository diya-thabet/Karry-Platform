using Karry.Modules.Documents.Application;

namespace Karry.Modules.Documents.Tests;

/// <summary>When last month's report is due on a company's clock (US-P3-INT-02 AC3).</summary>
[Trait("Story", "US-P3-INT-02")]
public sealed class MonthlyReportDueTests
{
    [Theory]
    [InlineData("Africa/Tunis", "2026-04-01T05:59:00Z", null)] // 06:59 local
    [InlineData("Africa/Tunis", "2026-04-01T06:00:00Z", "2026-03-01")]
    [InlineData("Africa/Tunis", "2026-04-01T11:00:00Z", null)] // noon
    [InlineData("Africa/Tunis", "2026-04-17T08:00:00Z", "2026-03-01")] // not made on the 1st: a later day
    [InlineData("UTC", "2027-01-01T07:00:00Z", "2026-12-01")]
    [InlineData("Europe/Paris", "2026-03-29T05:00:00Z", "2026-02-01")] // the clocks moved forward that night
    [Trait("TestCase", "TC-P3-RPT-002")]
    public void Last_months_report_is_due_in_the_morning_on_the_companys_clock(string zone, string now, string? month)
    {
        var due = IssueDueReports.MonthDue(zone, DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture));

        due.Should().Be(month is null ? null : DateOnly.Parse(month, System.Globalization.CultureInfo.InvariantCulture));
    }
}
