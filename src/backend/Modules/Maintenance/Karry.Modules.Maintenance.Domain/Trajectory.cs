namespace Karry.Modules.Maintenance.Domain;

/// <summary>The work of one verified day, in the meter's unit.</summary>
public sealed record DayAmount(DateOnly Day, decimal Amount);

/// <summary>What a part had used up by the end of a day. <paramref name="Estimated"/> speaks of the stretch that ends here.</summary>
public sealed record WearPoint(DateOnly Day, decimal Used, bool Estimated);

/// <summary>What the history of one rating of a fitted part is drawn from.</summary>
public sealed record TrajectoryInput
{
    public required DateOnly Installed { get; init; }

    public required DateOnly Today { get; init; }

    /// <summary>What has been used up today, as <c>rul-2</c> counts it from the meters.</summary>
    public required decimal Used { get; init; }

    /// <summary>The verified days of work, any order; empty for a rating in calendar days.</summary>
    public IReadOnlyList<DayAmount> Work { get; init; } = [];

    /// <summary>The fitting itself was recorded from memory, so nothing before today was measured.</summary>
    public bool FittingEstimated { get; init; }

    /// <summary>Today's figure is carried on from a failed meter.</summary>
    public bool TodayEstimated { get; init; }
}

/// <summary>
/// How a part's use built up (US-P4-ANA-01): walked back from today's figure by the verified days of work, so the line
/// always ends where the remaining life starts.
/// </summary>
public static class Trajectory
{
    public static IReadOnlyList<WearPoint> Of(TrajectoryInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var days = input.Work.Where(w => w.Day > input.Installed && w.Day < input.Today).OrderBy(w => w.Day).ToList();
        var points = new List<WearPoint> { new(input.Installed, 0m, input.FittingEstimated) };
        var after = input.Work.Where(w => w.Day >= input.Today).Sum(w => w.Amount) + days.Sum(w => w.Amount);
        foreach (var work in days)
        {
            after -= work.Amount;

            // The stretch up to the first verified day is a straight line nobody measured.
            var guessed = input.FittingEstimated || (points.Count == 1 && work.Day.DayNumber - input.Installed.DayNumber > 1);
            points.Add(new WearPoint(work.Day, Math.Clamp(input.Used - after, 0m, input.Used), guessed));
        }

        if (input.Today > input.Installed)
        {
            points.Add(Now(input, measured: points.Count > 1));
        }

        return points;
    }

    /// <summary>Today's point; the stretch to it is guessed when the fitting or the figure is, or no day was measured.</summary>
    private static WearPoint Now(TrajectoryInput input, bool measured)
    {
        var unmeasured = !measured && input.Today.DayNumber - input.Installed.DayNumber > 1;
        return new(input.Today, input.Used, input.FittingEstimated || input.TodayEstimated || unmeasured);
    }
}
