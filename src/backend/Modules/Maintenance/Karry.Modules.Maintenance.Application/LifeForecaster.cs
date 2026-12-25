using Karry.Modules.Assets.Contracts;
using Karry.Modules.FieldOps.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.Modules.Organization.Contracts;

namespace Karry.Modules.Maintenance.Application;

/// <summary>What the field says of a machine: its verified days of work, and what its meters showed on a shift.</summary>
public sealed class MachineWork(IVerifiedUsage usage, IWorkingDays calendar)
{
    public async Task<DailyRate> RateAsync(Guid assetId, string meterKind, CancellationToken cancellationToken)
    {
        var days = await usage.LastDaysAsync(new MachineMeter(assetId, meterKind), DailyRate.Window, cancellationToken).ConfigureAwait(false);
        return DailyRate.Of([.. days.Select(day => day.Amount)]);
    }

    /// <summary>The newer of the office's last reading and the end of the last approved shift entry.</summary>
    public async Task<MeterReading?> CurrentAsync(MeterSummary meter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(meter);
        var (_, newest) = await NewestAsync(meter, cancellationToken).ConfigureAwait(false);
        return newest is { } value ? new MeterReading(meter.MeterId, meter.Kind, value) : null;
    }

    /// <summary>What the meter showed last and when: the value and its date are of one reading.</summary>
    private async Task<(DateTimeOffset? At, decimal? Value)> NewestAsync(MeterSummary meter, CancellationToken cancellationToken)
    {
        var shift = await usage.LatestAsync(new MachineMeter(meter.AssetId, meter.Kind), cancellationToken).ConfigureAwait(false);
        return shift is not null && !(meter.LastReadAt >= shift.At) ? (shift.At, shift.Value) : (meter.LastReadAt, meter.LastValue);
    }

    /// <summary>
    /// A failed meter's last trusted value and the working days since, for parts fitted on these dates: from the value and
    /// time of its failure where they were recorded, else from its last reading. On no site there is no calendar to count on.
    /// </summary>
    public async Task<MeterFailure> FailureAsync(MeterSummary meter, Lookback look, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(meter);
        ArgumentNullException.ThrowIfNull(look);
        // A failure that was repaired since says nothing of this one.
        var failed = look.Changes.LastOrDefault(c => c.MeterId == meter.MeterId) is { Kind: "failed" } latest ? latest : null;
        var newest = await NewestAsync(meter, cancellationToken).ConfigureAwait(false);
        var failure = new MeterFailure(meter.MeterId, DayOf(failed?.At ?? newest.At ?? look.Now), failed?.Before ?? newest.Value);
        if (look.SiteId is not { } site)
        {
            return failure;
        }

        var days = new Dictionary<DateOnly, int>();
        foreach (var from in look.Fitted.Select(failure.BlindFrom).Distinct())
        {
            days[from] = await calendar.CountAsync(site, from.AddDays(1), DayOf(look.Now), cancellationToken).ConfigureAwait(false);
        }

        return failure with { WorkingDaysAfter = days };
    }

    private static DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(at.UtcDateTime);
}

/// <summary>Where and when a machine is looked at, with the events of its meters and the dates its parts were fitted.</summary>
public sealed record Lookback(Guid? SiteId, DateTimeOffset Now, IReadOnlyList<MeterChange> Changes)
{
    public IReadOnlyCollection<DateOnly> Fitted { get; init; } = [];
}

/// <summary>The remaining life of the parts still on a machine (US-P4-MNT-04), computed each time it is read.</summary>
public sealed class LifeForecaster(IMeterDirectory meters, IMeterEvents events, MachineWork work, TimeProvider clock)
{
    public async Task<IReadOnlyDictionary<InstallationId, RemainingLife>> OfAsync(Guid assetId, MachineParts parts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var fitted = parts.Installations.Where(i => i.RemovedAt is null).ToList();
        if (fitted.Count == 0)
        {
            return new Dictionary<InstallationId, RemainingLife>();
        }

        var dates = fitted.Select(i => DateOnly.FromDateTime(i.Part.InstalledAt.UtcDateTime)).ToHashSet();
        var state = await StateAsync(assetId, (parts.SiteId, dates), cancellationToken).ConfigureAwait(false);
        return fitted.ToDictionary(i => i.Id, i => RemainingLife.Of(Wear.Of(i.Part, state)));
    }

    private async Task<MachineState> StateAsync(Guid assetId, (Guid? SiteId, IReadOnlyCollection<DateOnly> Fitted) on, CancellationToken cancellationToken)
    {
        var counting = (await meters.OfAssetAsync(assetId, cancellationToken).ConfigureAwait(false)).Where(m => m.Status != "replaced").ToList();
        var recorded = await events.OfMetersAsync([.. counting.Select(m => m.MeterId)], cancellationToken).ConfigureAwait(false);
        var look = new Lookback(on.SiteId, clock.GetUtcNow(), [.. recorded.Select(e => new MeterChange(e.MeterId, e.Kind, e.OccurredAt, e.ValueBefore, e.ValueAfter))]) { Fitted = on.Fitted };
        var current = new List<MeterReading>();
        var failures = new List<MeterFailure>();
        var rates = new Dictionary<string, DailyRate>();
        foreach (var meter in counting)
        {
            if (await work.CurrentAsync(meter, cancellationToken).ConfigureAwait(false) is { } reading)
            {
                current.Add(reading);
            }

            if (meter.Status == "failed")
            {
                failures.Add(await work.FailureAsync(meter, look, cancellationToken).ConfigureAwait(false));
            }

            rates[meter.Kind] = await work.RateAsync(assetId, meter.Kind, cancellationToken).ConfigureAwait(false);
        }

        return new MachineState { Now = look.Now, Current = current, Failures = failures, Changes = look.Changes, Rates = rates };
    }
}
