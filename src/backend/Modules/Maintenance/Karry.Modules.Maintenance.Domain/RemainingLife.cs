namespace Karry.Modules.Maintenance.Domain;

/// <summary>Why one of a part's ratings gives no figure, or gives one of zero.</summary>
public static class LifeReasons
{
    public const string Overdue = "overdue";
    public const string NoReading = "no_reading";
    public const string MeterFailed = "meter_failed";
    public const string NotEnoughData = "not_enough_data";
    public const string NoUsage = "no_usage";
}

/// <summary>A machine's usual use in a day, and how many days of work it was taken from.</summary>
public sealed record DailyRate
{
    /// <summary>The window of the latest operating days, and the fewest of them that say anything (MNT-04 AC2).</summary>
    public const int Window = 30;

    public const int FewestDays = 7;

    /// <summary>Per operating day; null below <see cref="FewestDays"/>.</summary>
    public decimal? PerDay { get; init; }

    public required int Days { get; init; }

    /// <summary>
    /// The mean of the last 30 operating days with the highest and lowest tenth left out. <paramref name="usage"/> is one
    /// figure per day of verified work, oldest first: a day without any is not a day of zero.
    /// </summary>
    public static DailyRate Of(IReadOnlyList<decimal> usage)
    {
        ArgumentNullException.ThrowIfNull(usage);
        var latest = usage.TakeLast(Window).Order().ToList();
        if (latest.Count < FewestDays)
        {
            return new DailyRate { Days = latest.Count };
        }

        var trim = latest.Count / 10;
        return new DailyRate { PerDay = latest.Skip(trim).Take(latest.Count - (2 * trim)).Average(), Days = latest.Count };
    }
}

/// <summary>One rating of a fitted part with what has been used of it.</summary>
public sealed record RatedUse
{
    public required string Unit { get; init; }

    public required decimal Rating { get; init; }

    /// <summary>Used since the fitting, in the same unit; null when it cannot be known.</summary>
    public decimal? Used { get; init; }

    public DailyRate? Rate { get; init; }

    /// <summary>Part of <see cref="Used"/> was not measured: the meter has failed.</summary>
    public bool Estimated { get; init; }

    /// <summary>Why <see cref="Used"/> is not known (<see cref="LifeReasons"/>).</summary>
    public string? Unknown { get; init; }
}

/// <summary>What one rating gives, with the figures it came from (MNT-04 AC4).</summary>
public sealed record LifeEstimate
{
    public required RatedUse Input { get; init; }

    /// <summary>How hard the material is on the part (δ); 1 when it makes no difference.</summary>
    public required decimal Severity { get; init; }

    /// <summary>Whole days left, rounded down; 0 when overdue, null when it cannot be told.</summary>
    public int? Days { get; init; }

    public string? Why { get; init; }
}

/// <summary>Remaining useful life of one part (engine §10.5): the rating that runs out first.</summary>
public sealed record RemainingLife
{
    /// <summary>Changes whenever a figure could change for the same inputs.</summary>
    public const string Formula = "rul-2";

    public required IReadOnlyList<LifeEstimate> Estimates { get; init; }

    /// <summary>Beyond a century no date is given: a part that hardly wears would end past the calendar.</summary>
    public const int FarthestDays = 36_500;

    public string FormulaVersion { get; init; } = Formula;

    /// <summary>The rating with the fewest days left; null when no rating gives a figure.</summary>
    public LifeEstimate? Limiting => Estimates.Where(e => e.Days is not null).MinBy(e => e.Days);

    public static RemainingLife Of(IReadOnlyList<RatedUse> uses, decimal severity = 1m)
    {
        ArgumentNullException.ThrowIfNull(uses);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(severity);
        return new RemainingLife { Estimates = [.. uses.Select(use => Estimate(use, severity))] };
    }

    private const string CalendarDays = "days";

    private static LifeEstimate Estimate(RatedUse use, decimal severity)
    {
        // Days go by whatever the material is, one a day, without any history.
        var calendar = use.Unit == CalendarDays;
        var estimate = new LifeEstimate { Input = use, Severity = calendar ? 1m : severity };
        if (use.Used is not { } used)
        {
            return estimate with { Why = use.Unknown ?? LifeReasons.NoReading };
        }

        return used >= use.Rating
            ? estimate with { Days = 0, Why = LifeReasons.Overdue }
            : AtRate(estimate, use.Rating - used, calendar ? 1m : use.Rate?.PerDay);
    }

    private static LifeEstimate AtRate(LifeEstimate estimate, decimal left, decimal? perDay) => perDay switch
    {
        null => estimate with { Why = LifeReasons.NotEnoughData },
        0 => estimate with { Why = LifeReasons.NoUsage },
        { } rate => estimate with { Days = WholeDays(left / (rate * estimate.Severity)) },
    };

    // A machine that hardly works would give more days than a calendar holds.
    private static int WholeDays(decimal days) => (int)Math.Min(Math.Floor(days), int.MaxValue);
}
