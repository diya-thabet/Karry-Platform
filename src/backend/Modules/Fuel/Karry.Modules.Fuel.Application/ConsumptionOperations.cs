using Karry.Modules.Assets.Contracts;
using Karry.Modules.Fuel.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Fuel.Application;

/// <summary>One interval of a machine, as read: what it burnt, and what it was compared with.</summary>
public sealed record ConsumptionLine
{
    public required Guid DispenseId { get; init; }

    public required DateTimeOffset At { get; init; }

    public required Guid PreviousDispenseId { get; init; }

    public required DateTimeOffset PreviousAt { get; init; }

    /// <summary>Where each of the two refuels was filled: the page that lists it.</summary>
    public required Guid StorageId { get; init; }

    public required Guid PreviousStorageId { get; init; }

    public required decimal Litres { get; init; }

    /// <summary>Hours or kilometres since the previous refuel; null without two readings of one meter.</summary>
    public decimal? Usage { get; init; }

    /// <summary><c>hours</c> or <c>km</c>: what <see cref="Usage"/> counts and <see cref="Rate"/> is per.</summary>
    public string? MeterKind { get; init; }

    /// <summary>Litres per hour or per kilometre; null when the meter did not advance.</summary>
    public decimal? Rate { get; init; }

    public Baseline? Baseline { get; init; }

    /// <summary>The meter did not count for part of the interval (US-P3-FUEL-06 AC1).</summary>
    public bool Estimated { get; init; }

    public decimal? DeviationPercent { get; init; }

    public bool Anomaly { get; init; }
}

/// <summary>A machine's consumption, newest interval first (US-P3-FUEL-06).</summary>
public sealed record ConsumptionReport
{
    public required Guid AssetId { get; init; }

    public required string AssetCode { get; init; }

    public required IReadOnlyList<ConsumptionLine> Intervals { get; init; }
}

/// <summary>Reads a machine's consumption, for someone who may read the storages of its site.</summary>
public sealed class ConsumptionOperations(ConsumptionReading reading, IAssetDirectory assets, IMeterDirectory meters, FuelCaller caller)
{
    /// <summary>The most intervals one read returns.</summary>
    public const int Take = 50;

    public static readonly Error NotFound = Error.NotFound("fuel.machine_not_found", "Unknown machine.");

    public async Task<Result<ConsumptionReport>> ReportAsync(Guid assetId, CancellationToken cancellationToken)
    {
        var now = caller.Clock.GetUtcNow();
        if (await SeenAsync(assetId, now, cancellationToken).ConfigureAwait(false) is not { } machine)
        {
            return NotFound;
        }

        var assessment = await reading.SinceAsync(now - ConsumptionReading.History, cancellationToken).ConfigureAwait(false);
        var filledFrom = assessment.Refuels.ToDictionary(r => r.Id, r => r.StorageId);
        var lines = new List<ConsumptionLine>();
        foreach (var judged in assessment.Intervals.Where(i => i.Interval.Current.AssetId == assetId).Reverse().Take(Take))
        {
            lines.Add(await LineAsync(judged, filledFrom, cancellationToken).ConfigureAwait(false));
        }

        return new ConsumptionReport { AssetId = assetId, AssetCode = machine.Code, Intervals = lines };
    }

    /// <summary>The machine, when it exists and is now on a site whose storages the caller may read.</summary>
    private async Task<AssetSummary?> SeenAsync(Guid assetId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var machine = await assets.FindAsync(assetId, cancellationToken).ConfigureAwait(false);
        var site = machine?.SiteAt(now);
        return site is { } on && caller.ScopeOf(FuelPermissions.StoragesRead).CoversSite(on) ? machine : null;
    }

    private async Task<ConsumptionLine> LineAsync(IntervalAssessment judged, Dictionary<Guid, Guid> filledFrom, CancellationToken cancellationToken)
    {
        var (interval, baseline) = (judged.Interval, judged.Baseline);
        var meter = interval.Current.MeterId is { } id ? await meters.FindAsync(id, cancellationToken).ConfigureAwait(false) : null;
        return new ConsumptionLine
        {
            DispenseId = interval.Current.Id,
            At = interval.Current.At,
            PreviousDispenseId = interval.Previous.Id,
            PreviousAt = interval.Previous.At,
            StorageId = filledFrom[interval.Current.Id],
            PreviousStorageId = filledFrom[interval.Previous.Id],
            Litres = interval.Current.Litres,
            Usage = interval.Usage,
            MeterKind = meter?.Kind,
            Rate = interval.Rate is { } rate ? Math.Round(rate, 3) : null,
            Baseline = baseline,
            DeviationPercent = baseline is not null && interval.Rate is { } burnt ? Math.Round(baseline.DeviationOf(burnt) * 100m, 2) : null,
            Estimated = interval.Estimated,
            Anomaly = judged.IsAnomaly,
        };
    }
}
