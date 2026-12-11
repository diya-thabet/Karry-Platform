using System.Globalization;
using NodaTime;

namespace Karry.Modules.Documents.Contracts;

/// <summary>
/// A month of the company's report (ADR-0053 §1): from midnight on its 1st to midnight on the next 1st, on the company's
/// clock. A record counts in it by the time the server took it, so a late upload falls in the next month, never in none.
/// </summary>
public sealed record ReportPeriod
{
    /// <summary>The first day of the month.</summary>
    public required DateOnly Month { get; init; }

    /// <summary>The company's IANA time zone.</summary>
    public required string TimeZone { get; init; }

    /// <summary>The first instant of the month (UTC).</summary>
    public required DateTimeOffset From { get; init; }

    /// <summary>The first instant after it (UTC).</summary>
    public required DateTimeOffset To { get; init; }

    public static ReportPeriod Of(DateOnly month, string timeZone)
    {
        var first = new DateOnly(month.Year, month.Month, 1);
        var zone = ZoneOf(timeZone);
        return new() { Month = first, TimeZone = timeZone, From = Midnight(first, zone), To = Midnight(first.AddMonths(1), zone) };
    }

    /// <summary>The month, on the company's clock, an instant falls in.</summary>
    public DateOnly MonthOf(DateTimeOffset at)
    {
        var local = Instant.FromDateTimeOffset(at).InZone(ZoneOf(TimeZone));
        return new DateOnly(local.Year, local.Month, 1);
    }

    private static DateTimeZone ZoneOf(string timeZone) => DateTimeZoneProviders.Tzdb[timeZone];

    // The start of the day, which is not midnight in the few zones that skip it when the clocks go forward.
    private static DateTimeOffset Midnight(DateOnly day, DateTimeZone zone) =>
        zone.AtStartOfDay(LocalDate.FromDateOnly(day)).ToInstant().ToDateTimeOffset();
}

/// <summary>One figure of the report: a stable code, its value written the same way everywhere, and what it is about.</summary>
public sealed record ReportLine(string Code, string Value)
{
    /// <summary>The machine or thing a figure is about; none for a figure of the whole company.</summary>
    public string? Subject { get; init; }

    public static ReportLine Count(string code, int count) => new(code, count.ToString(CultureInfo.InvariantCulture));

    /// <summary>A number with so many decimals, whatever scale it was computed or stored with.</summary>
    public static ReportLine Number(string code, decimal value, int decimals) =>
        new(code, Math.Round(value, decimals, MidpointRounding.ToEven).ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
}

/// <summary>
/// The figures a module owns for the monthly report (ADR-0053 §5), read for the current company (RLS): there is no
/// caller, as the job makes the report.
/// </summary>
public interface IReportFigures
{
    Task<IReadOnlyList<ReportLine>> ReadAsync(ReportPeriod period, CancellationToken cancellationToken);
}
