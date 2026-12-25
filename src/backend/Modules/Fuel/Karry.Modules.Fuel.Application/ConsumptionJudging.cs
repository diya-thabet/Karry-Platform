using System.Globalization;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.Fuel.Domain;
using Karry.Modules.Integrity.Contracts;

namespace Karry.Modules.Fuel.Application;

/// <summary>A refuel just stored, whose machine's intervals from it on are judged again.</summary>
public sealed record ArrivingRefuel(Guid AssetId, DateTimeOffset At, Guid SiteId);

/// <summary>
/// RULE-FUEL-05 kept in step with the refuels (US-P3-FUEL-07 AC2): when one arrives, even late, the intervals of its
/// machine from it on are judged again and each refuel's flag is opened, or closed as re-evaluated, in the upload's
/// transaction. The flag explains itself: the rate, what is usual, and against whose history (AC3).
/// </summary>
public sealed class ConsumptionJudging(ConsumptionReading reading, IMeterDirectory meters, IIntegrityFlags integrity)
{
    /// <summary>What a flag of this rule is about: the refuel that closed the interval.</summary>
    public const string Subject = "fuel_dispense";

    public async Task JudgeAsync(ArrivingRefuel arriving, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arriving);
        ArgumentNullException.ThrowIfNull(transaction);
        var assessment = await reading.SinceAsync(arriving.At - ConsumptionReading.History, cancellationToken).ConfigureAwait(false);
        // Where each refuel was filled: the flag names it, so its readers reach the page that lists the refuel.
        var filledFrom = assessment.Refuels.ToDictionary(r => r.Id, r => r.StorageId);
        var affected = assessment.Intervals.Where(i => i.Interval.Current.AssetId == arriving.AssetId && i.Interval.Current.At >= arriving.At);
        foreach (var judged in affected)
        {
            var machine = assessment.Machines[arriving.AssetId];
            IReadOnlyList<Finding> findings = judged.IsAnomaly
                ? [await FindingAsync(new Anomaly(machine, judged, filledFrom[judged.Interval.Current.Id], filledFrom[judged.Interval.Previous.Id]), cancellationToken).ConfigureAwait(false)]
                : [];
            await integrity.SyncAsync(
                transaction.Connection, transaction.Transaction,
                new RuleFindings(new FlagSubject(Subject, judged.Interval.Current.Id), IntegrityRules.FuelConsumption, machine.SiteAt(judged.Interval.Current.At) ?? arriving.SiteId, findings), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>An anomalous interval of a machine, and where its two refuels were filled.</summary>
    private sealed record Anomaly(AssetSummary Machine, IntervalAssessment Judged, Guid StorageId, Guid PreviousStorageId);

    private async Task<Finding> FindingAsync(Anomaly found, CancellationToken cancellationToken)
    {
        var (machine, judged) = (found.Machine, found.Judged);
        var (interval, baseline) = (judged.Interval, judged.Baseline!);
        var rate = interval.Rate!.Value;
        var meter = await meters.FindAsync(interval.Current.MeterId!.Value, cancellationToken).ConfigureAwait(false);
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["asset"] = machine.Code,
            ["assetId"] = interval.Current.AssetId.ToString("D"),
            ["storageId"] = found.StorageId.ToString("D"),
            ["previousStorageId"] = found.PreviousStorageId.ToString("D"),
            ["meterKind"] = meter?.Kind ?? "hours",
            ["rate"] = Written(rate),
            ["expected"] = Written(baseline.Median),
            ["percent"] = Written(baseline.DeviationOf(rate) * 100m),
            ["source"] = baseline.Source,
            ["samples"] = baseline.Samples.ToString(CultureInfo.InvariantCulture),
            ["previousRefuel"] = interval.Previous.Id.ToString("D"),
            ["estimated"] = interval.Estimated ? "yes" : "no",
        };
        return new Finding("consumption", [new FlagSubject(Subject, interval.Previous.Id)], [], details);
    }

    private static string Written(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
