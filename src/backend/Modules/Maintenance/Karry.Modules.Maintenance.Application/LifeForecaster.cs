using Karry.Modules.Assets.Contracts;
using Karry.Modules.FieldOps.Contracts;
using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Application;

/// <summary>What the field says of a machine: its verified days of work, and what its meters showed on a shift.</summary>
public sealed class MachineWork(IVerifiedUsage usage, IShiftMeterReadings shifts)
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
}

/// <summary>The remaining life of the parts still on a machine (US-P4-MNT-04), computed each time it is read.</summary>
public sealed class LifeForecaster(IMeterDirectory meters, IMeterEvents events, MachineWork work, TimeProvider clock)
{
    public async Task<IReadOnlyDictionary<InstallationId, RemainingLife>> OfAsync(
        Guid assetId, IReadOnlyList<Installation> installations, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(installations);
        var fitted = installations.Where(i => i.RemovedAt is null).ToList();
        if (fitted.Count == 0)
        {
            return new Dictionary<InstallationId, RemainingLife>();
        }

        var state = await StateAsync(assetId, cancellationToken).ConfigureAwait(false);
        return fitted.ToDictionary(i => i.Id, i => RemainingLife.Of(Wear.Of(i.Part, state)));
    }

    private async Task<MachineState> StateAsync(Guid assetId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var counting = (await meters.OfAssetAsync(assetId, cancellationToken).ConfigureAwait(false)).Where(m => m.Status != "replaced").ToList();
        var current = new List<MeterReading>();
        var rates = new Dictionary<string, DailyRate>();
        foreach (var meter in counting)
        {
            if (await work.CurrentAsync(meter, now, cancellationToken).ConfigureAwait(false) is { } reading)
            {
                current.Add(reading);
            }

            rates[meter.Kind] = await work.RateAsync(assetId, meter.Kind, cancellationToken).ConfigureAwait(false);
        }

        var changes = await events.OfMetersAsync([.. counting.Select(m => m.MeterId)], cancellationToken).ConfigureAwait(false);
        return new MachineState
        {
            Now = now,
            Current = current,
            FailedMeters = [.. counting.Where(m => m.Status == "failed").Select(m => m.MeterId)],
            Changes = [.. changes.Select(e => new MeterChange(e.MeterId, e.Kind, e.OccurredAt, e.ValueBefore, e.ValueAfter))],
            Rates = rates,
        };
    }
}
