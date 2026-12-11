using Karry.Modules.Assets.Contracts;
using Karry.Modules.Fuel.Domain;
using Karry.Modules.Integrity.Contracts;

namespace Karry.Modules.Fuel.Application;

/// <summary>A stored refuel as consumption reads it back.</summary>
public sealed record RecordedRefuel
{
    public required Guid Id { get; init; }

    public required Guid AssetId { get; init; }

    public required Guid StorageId { get; init; }

    public required DateTimeOffset At { get; init; }

    public required decimal Litres { get; init; }

    /// <summary>When the server took it: the month the report counts it in.</summary>
    public DateTimeOffset ReceivedAt { get; init; }

    public Guid? MeterId { get; init; }

    public decimal? MeterReading { get; init; }
}

/// <summary>The company's refuels, as intervals judged with its own limits (ADR-0047).</summary>
public sealed record ConsumptionAssessment
{
    public required IReadOnlyList<IntervalAssessment> Intervals { get; init; }

    /// <summary>Every refuel read, oldest first, including a machine's first (which closes no interval).</summary>
    public required IReadOnlyList<RecordedRefuel> Refuels { get; init; }

    /// <summary>The machines the refuels are of; a machine the registry does not know is left out of the intervals.</summary>
    public required IReadOnlyDictionary<Guid, AssetSummary> Machines { get; init; }

    public required bool RuleEnabled { get; init; }
}

/// <summary>Reads the refuels back and judges their intervals (derived on read, so late data needs no recompute).</summary>
public sealed class ConsumptionReading(IDispenseStore refuels, IAssetDirectory assets, IMeterEvents events, IIntegrityFlags integrity)
{
    /// <summary>How far back a baseline can reach.</summary>
    public static readonly TimeSpan History = TimeSpan.FromDays(180);

    public async Task<ConsumptionAssessment> SinceAsync(DateTimeOffset since, CancellationToken cancellationToken)
    {
        var stored = await refuels.SinceAsync(since, cancellationToken).ConfigureAwait(false);
        return await AssessAsync(stored, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The intervals of these refuels, oldest first, judged with the company's limits.</summary>
    public async Task<ConsumptionAssessment> AssessAsync(IReadOnlyList<RecordedRefuel> stored, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var machines = new Dictionary<Guid, AssetSummary>();
        foreach (var id in stored.Select(r => r.AssetId).Distinct())
        {
            if (await assets.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } machine)
            {
                machines[id] = machine;
            }
        }

        var settings = await integrity.SettingsAsync(IntegrityRules.FuelConsumption, cancellationToken).ConfigureAwait(false);
        var limits = new AnomalyLimits
        {
            Deviation = settings.Thresholds["deviationPercent"] / 100m,
            EstimatedDeviation = settings.Thresholds["estimatedDeviationPercent"] / 100m,
            Score = settings.Thresholds["robustZ"],
            MinimumSamples = (int)settings.Thresholds["minIntervals"],
        };
        var known = stored.Where(r => machines.ContainsKey(r.AssetId)).Select(r => new Refuel
        {
            Id = r.Id,
            AssetId = r.AssetId,
            AssetType = machines[r.AssetId].Type,
            At = r.At,
            Litres = r.Litres,
            MeterId = r.MeterId,
            MeterReading = r.MeterReading,
        });
        var outages = await OutagesAsync(stored, cancellationToken).ConfigureAwait(false);
        return new ConsumptionAssessment { Intervals = Consumption.Assess(known, limits, outages), Refuels = stored, Machines = machines, RuleEnabled = settings.Enabled };
    }

    /// <summary>When each meter the refuels were read on did not count.</summary>
    private async Task<IReadOnlyList<MeterOutage>> OutagesAsync(IReadOnlyList<RecordedRefuel> stored, CancellationToken cancellationToken)
    {
        var outages = new List<MeterOutage>();
        foreach (var meter in stored.Select(r => r.MeterId).OfType<Guid>().Distinct())
        {
            var history = await events.OfMeterAsync(meter, cancellationToken).ConfigureAwait(false);
            outages.AddRange(MeterOutage.Of(meter, history.Select(e => (e.Kind, e.OccurredAt))));
        }

        return outages;
    }
}
