namespace Karry.Modules.Maintenance.Domain;

public enum DueState
{
    NotApplicable = 0,
    Ok = 1,
    DueSoon = 2,
    Overdue = 3,
}

/// <summary>When a task counts as due soon: days before its date, and a share of its use interval before its use (US-P4-MNT-07 AC2).</summary>
public sealed record DueWindow(int Days, int SharePercent)
{
    public static readonly DueWindow Default = new(7, 10);

    public const int MaxDays = 365;

    public bool IsValid() => Days is >= 0 and <= MaxDays && SharePercent is >= 0 and <= 100;
}

/// <summary>What a round of a task on a machine is counted from, and how far the machine has gone since.</summary>
public sealed record DueInput
{
    public required PlanInterval Interval { get; init; }

    /// <summary>The machine's meter kind (<c>hours</c> or <c>km</c>), or null when it has none.</summary>
    public required string? MeterKind { get; init; }

    /// <summary>The date the interval counts from (the last accepted round, a skip, or the baseline).</summary>
    public required DateOnly Anchor { get; init; }

    public required DateOnly Today { get; init; }

    /// <summary>The machine's verified use after the anchor, in the meter's unit.</summary>
    public required decimal UseSince { get; init; }

    public required DueWindow Window { get; init; }
}

/// <summary>Where a task stands on a machine: the state, and what is left of each part of the interval that counts.</summary>
public sealed record Due(DueState State, decimal? UseLeft, int? DaysLeft)
{
    /// <summary>Not due: the interval does not count on this machine.</summary>
    public static readonly Due Never = new(DueState.NotApplicable, null, null);

    /// <summary>
    /// The state from the interval, the use and the date. Overdue is past the date or past the use; due soon is inside
    /// the window (a share of the use interval, a number of days but never more than half of the interval's); a use part that does not match the machine's meter
    /// does not count, and a task with nothing left that counts does not apply to the machine.
    /// </summary>
    public static Due Of(DueInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var useLeft = input.Interval.CountsUseOn(input.MeterKind) ? input.Interval.Use - input.UseSince : null;
        var daysLeft = input.Interval.Days is { } days ? input.Anchor.AddDays(days).DayNumber - input.Today.DayNumber : (int?)null;
        return useLeft is null && daysLeft is null ? Never : new Due(StateOf(input, useLeft, daysLeft), useLeft, daysLeft);
    }

    private static DueState StateOf(DueInput input, decimal? useLeft, int? daysLeft)
    {
        if (useLeft < 0 || daysLeft < 0)
        {
            return DueState.Overdue;
        }

        var soonUse = (input.Interval.Use ?? 0m) * input.Window.SharePercent / 100m;
        return useLeft <= soonUse || daysLeft <= SoonDays(input) ? DueState.DueSoon : DueState.Ok;
    }

    /// <summary>A weekly task is not due again the day after it was done because the window is a week.</summary>
    private static int SoonDays(DueInput input) => Math.Min(input.Window.Days, (input.Interval.Days ?? 0) / 2);
}
