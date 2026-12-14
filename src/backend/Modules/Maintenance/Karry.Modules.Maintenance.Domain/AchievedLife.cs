using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Domain;

/// <summary>What a meter showed (<c>hours</c> or <c>km</c>), with at most one decimal.</summary>
public sealed record MeterReading(Guid MeterId, string Kind, decimal Value);

/// <summary>A meter event of the asset registry: <c>replaced</c>, <c>reset</c> (both values), <c>failed</c> or <c>repaired</c>.</summary>
public sealed record MeterChange(Guid MeterId, string Kind, DateTimeOffset At, decimal? Before, decimal? After);

/// <summary>A part's time on a machine, from the fitting to the removal.</summary>
public sealed record Fitting
{
    public required DateTimeOffset InstalledAt { get; init; }

    public required DateTimeOffset RemovedAt { get; init; }

    public required IReadOnlyList<MeterReading> AtInstall { get; init; }

    public required IReadOnlyList<MeterReading> AtRemoval { get; init; }

    public IReadOnlyList<MeterChange> Changes { get; init; } = [];
}

/// <summary>How long a part lasted in one unit; an estimate when the meter failed meanwhile (US-P4-MNT-03).</summary>
public sealed record AchievedLife(string Unit, decimal Amount, bool Estimated)
{
    public static readonly Error ReadingMissing = Error.Validation(
        "maintenance.reading_missing", "Give the reading of every meter that was read when the part was fitted.");

    public static readonly Error ReadingWentBack = Error.Validation(
        "maintenance.reading_went_back", "A reading is lower than at the fitting; record the meter's replacement or reset first.");

    /// <summary>One entry per meter, then the calendar days. Tonnes wait for production figures (ADR-0055).</summary>
    public static Result<IReadOnlyList<AchievedLife>> Of(Fitting fitting)
    {
        ArgumentNullException.ThrowIfNull(fitting);
        var lives = new List<AchievedLife>();
        foreach (var start in fitting.AtInstall)
        {
            if (fitting.AtRemoval.FirstOrDefault(r => r.MeterId == start.MeterId) is not { } end)
            {
                return ReadingMissing;
            }

            var between = Between(fitting, start.MeterId);
            var ran = end.Value - start.Value + between.Sum(Hidden);
            if (ran < 0)
            {
                return ReadingWentBack;
            }

            lives.Add(new AchievedLife(start.Kind, ran, between.Any(change => change.Kind == "failed")));
        }

        var days = DateOnly.FromDateTime(fitting.RemovedAt.UtcDateTime).DayNumber - DateOnly.FromDateTime(fitting.InstalledAt.UtcDateTime).DayNumber;
        lives.Add(new AchievedLife("days", days, Estimated: false));
        return lives;
    }

    /// <summary>A meter's events after the fitting and up to the removal.</summary>
    private static List<MeterChange> Between(Fitting fitting, Guid meterId) =>
        [.. fitting.Changes.Where(c => c.MeterId == meterId && c.At > fitting.InstalledAt && c.At <= fitting.RemovedAt)];

    /// <summary>What a replacement or a reset takes out of the plain difference of readings.</summary>
    private static decimal Hidden(MeterChange change) =>
        change.Kind is "replaced" or "reset" ? (change.Before ?? 0) - (change.After ?? 0) : 0;
}
