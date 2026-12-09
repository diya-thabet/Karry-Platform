using NodaTime;

namespace Karry.Modules.Fuel.Application;

/// <summary>The day of an instant on a site's clock.</summary>
public static class SiteDay
{
    /// <summary>The first instant of a day on a site's clock.</summary>
    public static DateTimeOffset StartOf(DateOnly day, string? timeZone)
    {
        var zone = DateTimeZoneProviders.Tzdb.GetZoneOrNull(timeZone ?? "UTC") ?? DateTimeZone.Utc;
        return new LocalDate(day.Year, day.Month, day.Day).AtStartOfDayInZone(zone).ToDateTimeOffset().ToUniversalTime();
    }

    public static DateOnly Of(DateTimeOffset instant, string? timeZone)
    {
        var zone = DateTimeZoneProviders.Tzdb.GetZoneOrNull(timeZone ?? "UTC") ?? DateTimeZone.Utc;
        var date = Instant.FromDateTimeOffset(instant).InZone(zone).Date;
        return new DateOnly(date.Year, date.Month, date.Day);
    }
}
