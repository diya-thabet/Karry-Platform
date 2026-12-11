using System.Globalization;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.Documents.Contracts;
using Karry.Modules.Fuel.Domain;

namespace Karry.Modules.Fuel.Application;

/// <summary>The refuels the monthly report is made from: every one the server had by an instant, oldest first.</summary>
public interface IReportedRefuels
{
    Task<IReadOnlyList<RecordedRefuel>> ReceivedBeforeAsync(DateTimeOffset instant, CancellationToken cancellationToken);
}

/// <summary>
/// The report's fuel figures (ADR-0053 §2 and §3): each machine's month against its fixed baseline, with everything a
/// figure was computed from, and the value at the price in force. A refuel counts in the month the server took it, and
/// each machine is read from its first refuel, however old, so the baseline never moves.
/// </summary>
public sealed class FuelFigures(IReportedRefuels refuels, ConsumptionReading reading, IMeterDirectory meters, IFuelPriceStore prices) : IReportFigures
{
    public async Task<IReadOnlyList<ReportLine>> ReadAsync(ReportPeriod period, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(period);
        var stored = await refuels.ReceivedBeforeAsync(period.To, cancellationToken).ConfigureAwait(false);
        var assessed = await reading.AssessAsync(stored, cancellationToken).ConfigureAwait(false);
        var saving = FuelSavings.Of(await StretchesAsync(assessed, period, cancellationToken).ConfigureAwait(false), period.Month);
        var price = await PriceAsync(period, cancellationToken).ConfigureAwait(false);
        return [.. Totals(saving, price), .. saving.Machines.SelectMany(m => Machine(assessed.Machines[m.AssetId].Code, m))];
    }

    private async Task<IReadOnlyList<BurnedStretch>> StretchesAsync(ConsumptionAssessment assessed, ReportPeriod period, CancellationToken cancellationToken)
    {
        var received = assessed.Refuels.ToDictionary(r => r.Id, r => r.ReceivedAt);
        var kinds = new Dictionary<Guid, string>();
        foreach (var id in assessed.Intervals.Select(i => i.Interval.Current.MeterId).OfType<Guid>().Distinct())
        {
            kinds[id] = (await meters.FindAsync(id, cancellationToken).ConfigureAwait(false))?.Kind ?? "hours";
        }

        return [.. assessed.Intervals
            .Select(i => i.Interval)
            .Where(i => i.Current.MeterId is not null)
            .Select(i => BurnedStretch.Of(i, kinds[i.Current.MeterId!.Value], period.MonthOf(received[i.Current.Id])))
            .OfType<BurnedStretch>()];
    }

    /// <summary>The price in force for the month among those set before it ended.</summary>
    private async Task<FuelPrice?> PriceAsync(ReportPeriod period, CancellationToken cancellationToken)
    {
        var all = await prices.ListAsync(cancellationToken).ConfigureAwait(false);
        return FuelPrice.InForce(all.Where(p => p.SetAt < period.To), period.Month);
    }

    private static IEnumerable<ReportLine> Totals(FuelSaving saving, FuelPrice? price)
    {
        yield return ReportLine.Count("fuel.machines_compared", saving.Machines.Count);
        yield return ReportLine.Count("fuel.machines_without_baseline", saving.MachinesWithoutBaseline);
        if (saving.Machines.Count == 0)
        {
            yield break;
        }

        yield return ReportLine.Number("fuel.saved_litres", saving.SavedLitres, 1);
        if (price is null)
        {
            yield break;
        }

        yield return ReportLine.Number("fuel.price_per_litre", price.PricePerLitre, 4);
        yield return new ReportLine("fuel.price_currency", price.Currency);
        yield return new ReportLine("fuel.price_month", Written(price.Month));
        yield return ReportLine.Number("fuel.saved_value", saving.ValueAt(price.PricePerLitre)!.Value, 2);
    }

    // The subject is the machine's code and its meter kind: a machine measured in both is two comparisons.
    private static IEnumerable<ReportLine> Machine(string code, MachineSaving machine)
    {
        var subject = $"{code}|{machine.MeterKind}";
        ReportLine[] lines =
        [
            new("fuel.machine.baseline_months", string.Join(' ', machine.BaselineMonths.Select(Written))),
            ReportLine.Number("fuel.machine.baseline_litres", machine.Baseline.Litres, 1),
            ReportLine.Number("fuel.machine.baseline_use", machine.Baseline.Usage, 1),
            ReportLine.Count("fuel.machine.baseline_intervals", machine.Baseline.Intervals),
            ReportLine.Number("fuel.machine.month_litres", machine.Month.Litres, 1),
            ReportLine.Number("fuel.machine.month_use", machine.Month.Usage, 1),
            ReportLine.Number("fuel.machine.saved_litres", machine.SavedLitres, 1),
        ];
        return lines.Select(line => line with { Subject = subject });
    }

    private static string Written(DateOnly month) => month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
}
