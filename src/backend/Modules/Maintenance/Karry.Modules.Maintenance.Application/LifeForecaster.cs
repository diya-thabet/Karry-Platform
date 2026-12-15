using Karry.Modules.Assets.Contracts;
using Karry.Modules.FieldOps.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.Modules.Organization.Contracts;

namespace Karry.Modules.Maintenance.Application;

/// <summary>What the field says of a machine: its verified days of work, and what its meters showed on a shift.</summary>
public sealed class MachineWork(IVerifiedUsage usage, IShiftMeterReadings shifts, IWorkingDays calendar)
{
    public async Task<DailyRate> RateAsync(Guid assetId, string meterKind, CancellationToken cancellationToken)
    {
        var days = await usage.OfAssetAsync(assetId, meterKind, cancellationToken).ConfigureAwait(false);
        return DailyRate.Of([.. days.Select(day => day.Amount)]);
    }

    /// <summary>The newer of the office's last reading and the last one a shift wrote down.</summary>
    public async Task<MeterReading?> CurrentAsync(MeterSummary meter, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(meter);
        var shift = (await shifts.AroundAsync(meter.AssetId, meter.Kind, now, cancellationToken).ConfigureAwait(false)).Before;
        var newest = shift is not null && !(meter.LastReadAt >= shift.At) ? shift.Value : meter.LastValue;
        return newest is { } value ? new MeterReading(meter.MeterId, meter.Kind, value) : null;
    }

    /// <summary>
    /// A failed meter's last trusted value and the working days since: from the value and time of its failure where they
    /// were recorded, else from its last reading.
    /// </summary>
    public async Task<MeterFailure> FailureAsync(MeterSummary meter, Lookback look, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(meter);
        ArgumentNullException.ThrowIfNull(look);
        var failed = look.Changes.LastOrDefault(c => c.MeterId == meter.MeterId && c.Kind == "failed");
        var last = failed?.Before ?? (await CurrentAsync(meter, look.Now, cancellationToken).ConfigureAwait(false))?.Value;
        var since = DayOf(failed?.At ?? meter.LastReadAt ?? look.Now).AddDays(1);
        var days = look.SiteId is { } site ? await calendar.CountAsync(site, since, DayOf(look.Now), cancellationToken).ConfigureAwait(false) : 0;
        return new MeterFailure(meter.MeterId, last, days);
    }

    private static DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(at.UtcDateTime);
}

/// <summary>Where and when a machine is looked at, with the events of its meters.</summary>
public sealed record Lookback(Guid? SiteId, DateTimeOffset Now, IReadOnlyList<MeterChange> Changes);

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

        var state = await StateAsync(assetId, parts.SiteId, cancellationToken).ConfigureAwait(false);
        return fitted.ToDictionary(i => i.Id, i => RemainingLife.Of(Wear.Of(i.Part, state)));
    }

    private async Task<MachineState> StateAsync(Guid assetId, Guid? siteId, CancellationToken cancellationToken)
    {
        var counting = (await meters.OfAssetAsync(assetId, cancellationToken).ConfigureAwait(false)).Where(m => m.Status != "replaced").ToList();
        var recorded = await events.OfMetersAsync([.. counting.Select(m => m.MeterId)], cancellationToken).ConfigureAwait(false);
        var look = new Lookback(siteId, clock.GetUtcNow(), [.. recorded.Select(e => new MeterChange(e.MeterId, e.Kind, e.OccurredAt, e.ValueBefore, e.ValueAfter))]);
        var current = new List<MeterReading>();
        var failures = new List<MeterFailure>();
        var rates = new Dictionary<string, DailyRate>();
        foreach (var meter in counting)
        {
            if (await work.CurrentAsync(meter, look.Now, cancellationToken).ConfigureAwait(false) is { } reading)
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
