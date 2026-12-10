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
        var affected = assessment.Intervals.Where(i => i.Interval.Current.AssetId == arriving.AssetId && i.Interval.Current.At >= arriving.At);
        foreach (var judged in affected)
        {
            var machine = assessment.Machines[arriving.AssetId];
            IReadOnlyList<Finding> findings = judged.IsAnomaly ? [await FindingAsync(machine, judged, cancellationToken).ConfigureAwait(false)] : [];
            await integrity.SyncAsync(
                transaction.Connection, transaction.Transaction, new FlagSubject(Subject, judged.Interval.Current.Id), IntegrityRules.FuelConsumption,
                machine.SiteAt(judged.Interval.Current.At) ?? arriving.SiteId, findings, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<Finding> FindingAsync(AssetSummary machine, IntervalAssessment judged, CancellationToken cancellationToken)
    {
        var (interval, baseline) = (judged.Interval, judged.Baseline!);
        var rate = interval.Rate!.Value;
        var meter = await meters.FindAsync(interval.Current.MeterId!.Value, cancellationToken).ConfigureAwait(false);
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["asset"] = machine.Code,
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
