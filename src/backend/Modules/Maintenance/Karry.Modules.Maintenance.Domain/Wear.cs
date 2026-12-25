namespace Karry.Modules.Maintenance.Domain;

/// <summary>A meter that stands failed: when it failed, and the last value it can be trusted for.</summary>
public sealed record MeterFailure(Guid MeterId, DateOnly FailedOn, decimal? LastValid)
{
    /// <summary>
    /// The site's working days it has counted nothing, by the date they are counted after: the failure, or the fitting of a
    /// part put on since. A date is absent when the machine is on no site, so on no calendar.
    /// </summary>
    public IReadOnlyDictionary<DateOnly, int> WorkingDaysAfter { get; init; } = new Dictionary<DateOnly, int>();

    /// <summary>The date a part fitted then has to be estimated from: it did no work before its fitting.</summary>
    public DateOnly BlindFrom(DateOnly fitted) => fitted > FailedOn ? fitted : FailedOn;
}

/// <summary>What is known of a machine when the remaining life of its parts is worked out.</summary>
public sealed record MachineState
{
    public required DateTimeOffset Now { get; init; }

    /// <summary>The newest value each meter is known to have shown.</summary>
    public required IReadOnlyList<MeterReading> Current { get; init; }

    public required IReadOnlyList<MeterFailure> Failures { get; init; }

    public required IReadOnlyList<MeterChange> Changes { get; init; }

    /// <summary>The usual day of work, by meter kind (<c>hours</c>, <c>km</c>).</summary>
    public required IReadOnlyDictionary<string, DailyRate> Rates { get; init; }
}

/// <summary>What each rating of a fitted part has used up, on the machine as it is now.</summary>
public static class Wear
{
    private const string CalendarDays = "days";
    private const string Tonnes = "tonnes";

    public static IReadOnlyList<RatedUse> Of(FittedPart part, MachineState state)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(state);
        return [.. part.RatedLives.Select(rated => Use(part, rated, state))];
    }

    private static RatedUse Use(FittedPart part, RatedLife rated, MachineState state)
    {
        var use = new RatedUse { Unit = rated.Unit, Rating = rated.Amount };
        return rated.Unit switch
        {
            CalendarDays => use with { Used = Math.Max(0, DayOf(state.Now) - DayOf(part.InstalledAt)) },
            // No production is recorded yet (ADR-0055), so there are no tonnes to count.
            Tonnes => use with { Unknown = LifeReasons.NotEnoughData },
            _ => Metered(use with { Rate = state.Rates.GetValueOrDefault(rated.Unit) }, part, state),
        };
    }

    private static RatedUse Metered(RatedUse use, FittedPart part, MachineState state)
    {
        if (part.Readings.FirstOrDefault(r => r.Kind == use.Unit) is not { } start)
        {
            return use with { Unknown = LifeReasons.NoReading };
        }

        if (state.Failures.FirstOrDefault(f => f.MeterId == start.MeterId) is { } failure)
        {
            return Estimated(use, part, (start, failure), state);
        }

        return state.Current.FirstOrDefault(r => r.MeterId == start.MeterId) is { } now && SinceFitting(part, (start, now), state) is { } used
            ? use with { Used = used }
            : use with { Unknown = LifeReasons.NoReading };
    }

    /// <summary>
    /// A failed meter stands still, so what it showed last is carried on by the usual day of work for every working day
    /// since (engine §10.5, GE-13), and marked as an estimate (MNT-05). A part fitted while it stood failed starts from
    /// nothing used, and only the days since its fitting are carried on.
    /// </summary>
    private static RatedUse Estimated(RatedUse use, FittedPart part, (MeterReading Start, MeterFailure Failure) failed, MachineState state)
    {
        var (start, failure) = failed;
        var fitted = DateOnly.FromDateTime(part.InstalledAt.UtcDateTime);
        var until = fitted > failure.FailedOn ? 0m : failure.LastValid is { } value ? SinceFitting(part, (start, start with { Value = value }), state) : null;
        return until is { } used && use.Rate?.PerDay is { } perDay && failure.WorkingDaysAfter.TryGetValue(failure.BlindFrom(fitted), out var days)
            ? use with { Used = used + (perDay * days), Estimated = true }
            : use with { Unknown = LifeReasons.MeterFailed };
    }

    /// <summary>The achieved life so far, as at a removal today (P4.2); null when the readings contradict the fitting's.</summary>
    private static decimal? SinceFitting(FittedPart part, (MeterReading Start, MeterReading Now) read, MachineState state)
    {
        var lives = AchievedLife.Of(new Fitting
        {
            InstalledAt = part.InstalledAt,
            RemovedAt = state.Now,
            AtInstall = [read.Start],
            AtRemoval = [read.Now],
            Changes = state.Changes,
        });
        return lives.IsSuccess ? lives.Value[0].Amount : null;
    }

    private static int DayOf(DateTimeOffset at) => DateOnly.FromDateTime(at.UtcDateTime).DayNumber;
}
