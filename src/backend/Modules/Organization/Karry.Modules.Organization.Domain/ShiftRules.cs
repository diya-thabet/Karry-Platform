using System.Globalization;
using System.Text.RegularExpressions;
using Karry.SharedKernel.Results;
using NodaTime.Text;

namespace Karry.Modules.Organization.Domain;

/// <summary>Validation of shift patterns and non-working days (US-P1-ORG-02).</summary>
public static partial class ShiftRules
{
    public const int MaxShifts = 12;
    public const int CodeMaxLength = 16;
    public const int NameMaxLength = 60;
    public const int DayNameMaxLength = 100;

    private static readonly string[] DayCodes = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];
    private static readonly LocalTimePattern TimePattern = LocalTimePattern.CreateWithInvariantCulture("HH':'mm");

    public static IEqualityComparer<ShiftSnapshot> SnapshotComparer { get; } = new SnapshotEquality();

    /// <summary>
    /// The shifts of a version: 1–12, unique codes, "HH:mm" times, at least one weekday each, and no two shifts on the
    /// wall clock at the same time in the week (a field entry belongs to exactly one shift).
    /// </summary>
    public static Result<IReadOnlyList<ShiftDefinition>> Validate(IReadOnlyList<(string? Code, string? Name, string? Start, string? End, IReadOnlyList<string>? Days)>? shifts)
    {
        if (shifts is null || shifts.Count is 0 or > MaxShifts)
        {
            return Error.Validation("organization.shifts_invalid", $"A pattern has 1 to {MaxShifts} shifts.");
        }

        var result = new List<ShiftDefinition>();
        foreach (var (rawCode, rawName, rawStart, rawEnd, rawDays) in shifts)
        {
            var code = rawCode?.Trim().ToUpperInvariant() ?? string.Empty;
            if (!CodeFormat().IsMatch(code))
            {
                return Error.Validation("organization.shift_code_invalid", $"A shift code is 1 to {CodeMaxLength} letters, digits or dashes.").With("shift", code);
            }

            if (result.Any(s => s.Code == code))
            {
                return Error.Validation("organization.shift_code_duplicate", "Each shift of a pattern has its own code.").With("shift", code);
            }

            var name = rawName?.Trim() ?? string.Empty;
            if (name.Length is 0 or > NameMaxLength)
            {
                return Error.Validation("organization.shift_name_invalid", $"A shift name is 1 to {NameMaxLength} characters.").With("shift", code);
            }

            if (ParseTime(rawStart) is not { } start || ParseTime(rawEnd) is not { } end)
            {
                return Error.Validation("organization.shift_time_invalid", "Shift times are \"HH:mm\" on the site's clock.").With("shift", code);
            }

            var days = new List<DayOfWeek>();
            foreach (var day in rawDays ?? [])
            {
                var index = Array.IndexOf(DayCodes, day?.Trim().ToLowerInvariant());
                if (index < 0 || days.Contains((DayOfWeek)index))
                {
                    return Error.Validation("organization.shift_days_invalid", "Shift days are distinct \"mon\" to \"sun\".").With("shift", code);
                }

                days.Add((DayOfWeek)index);
            }

            if (days.Count == 0)
            {
                return Error.Validation("organization.shift_days_invalid", "A shift runs on at least one day.").With("shift", code);
            }

            result.Add(new ShiftDefinition(code, name, start, end, [.. days.OrderBy(d => ((int)d + 6) % 7)]));
        }

        if (FirstOverlap(result) is { } overlap)
        {
            return Error.Validation("organization.shifts_overlap", "Two shifts of a pattern cannot run at the same time.")
                .With("shifts", $"{overlap.A},{overlap.B}");
        }

        return result;
    }

    public static Result<(NonWorkingDayKind Kind, string Name)> ValidateDay(string? kind, string? name)
    {
        if (KindOf(kind) is not { } value)
        {
            return Error.Validation("organization.day_kind_invalid", "The kind is \"public-holiday\", \"closure\" or \"other\".");
        }

        var trimmed = name?.Trim() ?? string.Empty;
        return trimmed.Length is 0 or > DayNameMaxLength
            ? Error.Validation("organization.day_name_invalid", $"A name is 1 to {DayNameMaxLength} characters.")
            : (value, trimmed);
    }

    private static NonWorkingDayKind? KindOf(string? kind) => kind?.Trim().ToLowerInvariant() switch
    {
        "public-holiday" => NonWorkingDayKind.PublicHoliday,
        "closure" => NonWorkingDayKind.Closure,
        "other" => NonWorkingDayKind.Other,
        _ => null,
    };

    public static string KindCode(NonWorkingDayKind kind) => kind switch
    {
        NonWorkingDayKind.PublicHoliday => "public-holiday",
        NonWorkingDayKind.Closure => "closure",
        _ => "other",
    };

    public static string DayCode(DayOfWeek day) => DayCodes[(int)day];

    public static string TimeText(TimeOnly time) => time.ToString("HH':'mm", CultureInfo.InvariantCulture);

    public static IReadOnlyList<ShiftSnapshot> Snapshot(IReadOnlyList<ShiftDefinition> shifts)
    {
        ArgumentNullException.ThrowIfNull(shifts);
        return [.. shifts.Select(s => new ShiftSnapshot(s.Code, s.Name, TimeText(s.Start), TimeText(s.End), [.. s.Days.Select(DayCode)]))];
    }

    private static TimeOnly? ParseTime(string? text) =>
        text is not null && TimePattern.Parse(text.Trim()) is { Success: true } parsed ? parsed.Value.ToTimeOnly() : null;

    private const int MinutesPerWeek = 7 * 24 * 60;

    /// <summary>The first two spans of the week that overlap, by shift code; null when none do.</summary>
    private static (string A, string B)? FirstOverlap(List<ShiftDefinition> shifts)
    {
        var spans = shifts.SelectMany(Spans).ToList();
        for (var i = 0; i < spans.Count; i++)
        {
            var span = spans[i];
            var j = spans.FindIndex(i + 1, span.Overlaps);
            if (j >= 0)
            {
                return (span.Code, spans[j].Code);
            }
        }

        return null;
    }

    /// <summary>
    /// Minutes of the week a shift occupies on the wall clock (Monday 00:00 = 0), day by day, wrapping from Sunday to
    /// Monday.
    /// </summary>
    private static IEnumerable<WeekSpan> Spans(ShiftDefinition shift)
    {
        var length = (int)shift.WallLength().TotalMinutes;
        foreach (var day in shift.Days)
        {
            var from = ((((int)day + 6) % 7) * 24 * 60) + (shift.Start.Hour * 60) + shift.Start.Minute;
            var to = from + length;
            if (to <= MinutesPerWeek)
            {
                yield return new WeekSpan(shift.Code, from, to);
                continue;
            }

            yield return new WeekSpan(shift.Code, from, MinutesPerWeek);
            yield return new WeekSpan(shift.Code, 0, to - MinutesPerWeek);
        }
    }

    private readonly record struct WeekSpan(string Code, int From, int To)
    {
        public bool Overlaps(WeekSpan other) => From < other.To && other.From < To;
    }

    [GeneratedRegex("^[A-Z0-9][A-Z0-9-]{0,15}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodeFormat();

    private sealed class SnapshotEquality : IEqualityComparer<ShiftSnapshot>
    {
        public bool Equals(ShiftSnapshot? x, ShiftSnapshot? y) =>
            x is not null && y is not null && x.Code == y.Code && x.Name == y.Name && x.Start == y.Start && x.End == y.End && x.Days.SequenceEqual(y.Days);

        public int GetHashCode(ShiftSnapshot obj) => HashCode.Combine(obj?.Code, obj?.Start, obj?.End);
    }
}
