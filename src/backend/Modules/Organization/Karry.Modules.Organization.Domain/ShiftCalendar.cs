using NodaTime;
using NodaTime.TimeZones;

namespace Karry.Modules.Organization.Domain;

/// <summary>
/// Shift time (ADR-0024): wall-clock shifts on the site's clock, resolved with NodaTime. A start or end inside a
/// spring-forward gap moves forward by the gap; one inside a fall-back overlap takes the earlier offset.
/// </summary>
public static class ShiftCalendar
{
    /// <summary>Days of stored instances ahead of the site's today (US-P1-ORG-02 AC3).</summary>
    public const int StoredDays = 30;

    /// <summary>Longest range computed on request.</summary>
    public const int MaxComputedDays = 366;

    private static readonly ZoneLocalMappingResolver Resolver = Resolvers.CreateMappingResolver(Resolvers.ReturnEarlier, Resolvers.ReturnForwardShifted);

    /// <summary>The site's local date at an instant.</summary>
    public static DateOnly Today(string timeZone, DateTimeOffset now) =>
        Instant.FromDateTimeOffset(now).InZone(Zone(timeZone)).Date.ToDateOnly();

    /// <summary>
    /// The shifts starting on each local date from <paramref name="from"/> to <paramref name="to"/> (inclusive): the
    /// newest version effective on the date, nothing on a non-working day, ordered by start. A shift that the clock
    /// change makes empty (for example 02:30–03:00 on the night 02:00 becomes 03:00) does not happen that day.
    /// </summary>
    public static IReadOnlyList<ComputedShift> Compute(
        string timeZone, IReadOnlyList<(DateOnly EffectiveFrom, IReadOnlyList<ShiftDefinition> Shifts)> versions,
        IReadOnlySet<DateOnly> nonWorkingDays, DateOnly from, DateOnly to)
    {
        ArgumentNullException.ThrowIfNull(versions);
        ArgumentNullException.ThrowIfNull(nonWorkingDays);
        var zone = Zone(timeZone);
        var ordered = versions.OrderByDescending(v => v.EffectiveFrom).ToList();
        var result = new List<ComputedShift>();
        for (var date = from; date <= to; date = date.AddDays(1))
        {
            if (nonWorkingDays.Contains(date) || ordered.FirstOrDefault(v => v.EffectiveFrom <= date) is not { Shifts: { } shifts })
            {
                continue;
            }

            foreach (var shift in shifts.Where(s => s.RunsOn(date.DayOfWeek)))
            {
                var startDate = LocalDate.FromDateOnly(date);
                var endDate = shift.End > shift.Start ? startDate : startDate.PlusDays(1);
                var starts = zone.ResolveLocal(startDate.At(LocalTime.FromTimeOnly(shift.Start)), Resolver).ToDateTimeOffset().ToUniversalTime();
                var ends = zone.ResolveLocal(endDate.At(LocalTime.FromTimeOnly(shift.End)), Resolver).ToDateTimeOffset().ToUniversalTime();
                if (ends > starts)
                {
                    result.Add(new ComputedShift { Date = date, Code = shift.Code, Name = shift.Name, StartsAt = starts, EndsAt = ends, TimeZone = timeZone });
                }
            }
        }

        return [.. result.OrderBy(s => s.StartsAt).ThenBy(s => s.Code, StringComparer.Ordinal)];
    }

    /// <summary>How long before a shift's start a field entry still belongs to it (machines are warmed up; ADR-0034 §2).</summary>
    public static readonly TimeSpan EarlyStart = TimeSpan.FromMinutes(60);

    /// <summary>
    /// The shift a field entry made at <paramref name="instant"/> belongs to (ADR-0034 §2): the one running at that
    /// instant, else the one starting within <see cref="EarlyStart"/> after it; null when there is none (a gap between
    /// shifts, a non-working day). Computed from the rules, so an entry that arrives late resolves like one on time.
    /// </summary>
    public static ComputedShift? Resolve(
        string timeZone, IReadOnlyList<(DateOnly EffectiveFrom, IReadOnlyList<ShiftDefinition> Shifts)> versions,
        IReadOnlySet<DateOnly> nonWorkingDays, DateTimeOffset instant)
    {
        // A night shift that started yesterday may still run; a shift starting just after midnight may be early-started.
        var today = Today(timeZone, instant);
        var near = Compute(timeZone, versions, nonWorkingDays, today.AddDays(-1), today.AddDays(1));
        return near.FirstOrDefault(s => s.StartsAt <= instant && instant < s.EndsAt)
            ?? near.FirstOrDefault(s => s.StartsAt - EarlyStart <= instant && instant < s.StartsAt);
    }

    /// <summary>Whether a shift runs at <paramref name="instant"/>, or starts or ends within <paramref name="margin"/> of it.</summary>
    public static bool Covers(IReadOnlyList<ComputedShift> near, DateTimeOffset instant, TimeSpan margin)
    {
        ArgumentNullException.ThrowIfNull(near);
        return near.Any(s => s.StartsAt - margin <= instant && instant < s.EndsAt + margin);
    }

    private static DateTimeZone Zone(string timeZone) =>
        DateTimeZoneProviders.Tzdb.GetZoneOrNull(timeZone) ?? throw new ArgumentException($"Unknown time zone '{timeZone}'.", nameof(timeZone));
}
