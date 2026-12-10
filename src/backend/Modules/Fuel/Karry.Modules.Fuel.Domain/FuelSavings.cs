namespace Karry.Modules.Fuel.Domain;

/// <summary>
/// A measured stretch of a machine's work (ADR-0053 §2): what it burnt for how much use, counted in the month, on the
/// company's clock, of the refuel that closed it.
/// </summary>
public sealed record BurnedStretch
{
    public required Guid AssetId { get; init; }

    /// <summary><c>hours</c> or <c>km</c>: rates of different units are never added.</summary>
    public required string MeterKind { get; init; }

    /// <summary>The first day of the month.</summary>
    public required DateOnly Month { get; init; }

    public required decimal Litres { get; init; }

    public required decimal Usage { get; init; }

    /// <summary>The stretch of an interval, or null when it has no measured rate: no use read, or an estimate.</summary>
    public static BurnedStretch? Of(ConsumptionInterval interval, string meterKind, DateOnly month)
    {
        ArgumentNullException.ThrowIfNull(interval);
        if (interval.Estimated || interval.Usage is not > 0)
        {
            return null;
        }

        return new BurnedStretch
        {
            AssetId = interval.Current.AssetId,
            MeterKind = meterKind,
            Month = month,
            Litres = interval.Current.Litres,
            Usage = interval.Usage.Value,
        };
    }
}

/// <summary>Litres burnt over so much use, from so many intervals.</summary>
public sealed record BurnTotal(decimal Litres, decimal Usage, int Intervals)
{
    /// <summary>Litres per hour (or per kilometre).</summary>
    public decimal Rate => Litres / Usage;

    public static BurnTotal Of(IReadOnlyCollection<BurnedStretch> stretches) =>
        new(stretches.Sum(s => s.Litres), stretches.Sum(s => s.Usage), stretches.Count);
}

/// <summary>One machine's month against its own baseline: everything the figure was computed from (US-P3-INT-02 AC2).</summary>
public sealed record MachineSaving
{
    public required Guid AssetId { get; init; }

    public required string MeterKind { get; init; }

    public required IReadOnlyList<DateOnly> BaselineMonths { get; init; }

    public required BurnTotal Baseline { get; init; }

    public required BurnTotal Month { get; init; }

    /// <summary>What the month's use would have burnt at the baseline rate, less what it did; negative when it burnt more.</summary>
    public decimal SavedLitres => Math.Round((Baseline.Litres * Month.Usage / Baseline.Usage) - Month.Litres, 1, MidpointRounding.ToEven);
}

/// <summary>The company's month: the machines compared, and how many worked without a baseline to compare them with.</summary>
public sealed record FuelSaving(IReadOnlyList<MachineSaving> Machines, int MachinesWithoutBaseline)
{
    /// <summary>The sum of the machines' rounded figures, so the report's table adds up.</summary>
    public decimal SavedLitres => Machines.Sum(m => m.SavedLitres);

    /// <summary>The estimated value of the saved litres, or null when the company gave no price.</summary>
    public decimal? ValueAt(decimal? pricePerLitre) =>
        pricePerLitre is { } price ? Math.Round(SavedLitres * price, 2, MidpointRounding.ToEven) : null;
}

/// <summary>
/// Fuel saved in a month against each machine's baseline (ADR-0053 §2): a pure function of the measured stretches. A
/// machine's baseline is fixed: the first three months it has measured use in, all before the reported month, with
/// enough intervals between them.
/// </summary>
public static class FuelSavings
{
    public const int BaselineLength = 3;

    public const int MinimumBaselineIntervals = 8;

    public static FuelSaving Of(IEnumerable<BurnedStretch> stretches, DateOnly month)
    {
        ArgumentNullException.ThrowIfNull(stretches);
        var worked = stretches.GroupBy(s => (s.AssetId, s.MeterKind))
            .Where(machine => machine.Any(s => s.Month == month))
            .OrderBy(machine => machine.Key.AssetId).ThenBy(machine => machine.Key.MeterKind, StringComparer.Ordinal)
            .Select(machine => Compare([.. machine], month))
            .ToList();
        var compared = worked.OfType<MachineSaving>().ToList();
        return new FuelSaving(compared, worked.Count - compared.Count);
    }

    private static MachineSaving? Compare(IReadOnlyList<BurnedStretch> machine, DateOnly month)
    {
        var months = machine.Select(s => s.Month).Where(m => m < month).Distinct().Order().Take(BaselineLength).ToList();
        var baseline = machine.Where(s => months.Contains(s.Month)).ToList();
        if (months.Count < BaselineLength || baseline.Count < MinimumBaselineIntervals)
        {
            return null;
        }

        return new MachineSaving
        {
            AssetId = machine[0].AssetId,
            MeterKind = machine[0].MeterKind,
            BaselineMonths = months,
            Baseline = BurnTotal.Of(baseline),
            Month = BurnTotal.Of([.. machine.Where(s => s.Month == month)]),
        };
    }
}
