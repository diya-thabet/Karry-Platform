namespace Karry.Modules.Fuel.Domain;

/// <summary>One refuel of the site and period a fuel dashboard shows, with the interval it closes when there is one.</summary>
public sealed record BoardRefuel
{
    /// <summary>The day on the site's clock.</summary>
    public required DateOnly Day { get; init; }

    public required Refuel Refuel { get; init; }

    public required Guid StorageId { get; init; }

    public required string AssetCode { get; init; }

    /// <summary><c>hours</c> or <c>km</c>; null without a meter.</summary>
    public string? MeterKind { get; init; }

    /// <summary>The interval this refuel closes; null for a machine's first.</summary>
    public IntervalAssessment? Judged { get; init; }

    /// <summary>Where the interval's earlier refuel was filled.</summary>
    public Guid? PreviousStorageId { get; init; }
}

/// <summary>What a machine type burns per hour or per kilometre: the two are never added together.</summary>
public sealed record TypeRate
{
    public required string AssetType { get; init; }

    public required string MeterKind { get; init; }

    /// <summary>The litres of the intervals whose usage is known (not every litre the type took).</summary>
    public required decimal Litres { get; init; }

    public required decimal Usage { get; init; }

    public required decimal Rate { get; init; }
}

/// <summary>The litres filled in one calendar month.</summary>
public sealed record MonthLitres
{
    public required DateOnly Month { get; init; }

    public required decimal Litres { get; init; }

    public required int Refuels { get; init; }
}

/// <summary>One interval as a point: what it worked, what it burnt, and the two refuels it lies between (the drill-down).</summary>
public sealed record IntervalPoint
{
    public required Guid AssetId { get; init; }

    public required string AssetCode { get; init; }

    public required Guid DispenseId { get; init; }

    public required Guid StorageId { get; init; }

    public required Guid PreviousDispenseId { get; init; }

    public required Guid PreviousStorageId { get; init; }

    public required DateTimeOffset At { get; init; }

    public required decimal Litres { get; init; }

    /// <summary>Hours or kilometres, as <see cref="MeterKind"/> says.</summary>
    public required decimal Usage { get; init; }

    public required string MeterKind { get; init; }

    public required decimal Rate { get; init; }

    /// <summary>The usual rate it is compared with; null while there is too little history.</summary>
    public decimal? Usual { get; init; }

    /// <summary>The litres above what the usual rate would have burnt for the same work (never below zero).</summary>
    public decimal? ExcessLitres { get; init; }

    public bool Estimated { get; init; }

    /// <summary>
    /// Judged on read with the company's current limits (ADR-0047): not the open flags of the integrity dashboard, which a
    /// case may have closed.
    /// </summary>
    public bool Anomaly { get; init; }
}

/// <summary>What one machine took on one day.</summary>
public sealed record HeatCell
{
    public required DateOnly Day { get; init; }

    public required Guid AssetId { get; init; }

    public required string AssetCode { get; init; }

    public required decimal Litres { get; init; }

    /// <summary>An interval that ended that day was above normal.</summary>
    public bool Anomaly { get; init; }
}

/// <summary>The consumption figures of a fuel dashboard (US-P3-FUEL-08).</summary>
public sealed record FuelBoard
{
    /// <summary>The most intervals the deviation ranking holds.</summary>
    public const int TopCount = 10;

    /// <summary>The most points one dashboard carries: a year of a busy site is several times more.</summary>
    public const int MostPoints = 2000;

    public required IReadOnlyList<TypeRate> Rates { get; init; }

    public required IReadOnlyList<MonthLitres> Months { get; init; }

    /// <summary>
    /// The intervals with a rate, oldest first: all of them up to <see cref="MostPoints"/>, beyond that every anomaly and
    /// the newest of the others.
    /// </summary>
    public required IReadOnlyList<IntervalPoint> Intervals { get; init; }

    /// <summary>How many intervals the period has, shown or not.</summary>
    public required int IntervalCount { get; init; }

    /// <summary>
    /// The intervals that burnt the most litres above their usual rate. Litres, not percent: a small refuel far above
    /// normal matters less than a large one somewhat above, and litres compare hour and kilometre machines. Estimated
    /// intervals stay out: their usage is too low (the meter did not count), so their excess would be most of the refuel.
    /// </summary>
    public required IReadOnlyList<IntervalPoint> TopDeviations { get; init; }

    public required IReadOnlyList<HeatCell> Heat { get; init; }

    public static FuelBoard Of(IReadOnlyCollection<BoardRefuel> refuels)
    {
        ArgumentNullException.ThrowIfNull(refuels);
        var points = refuels.Select(Point).OfType<IntervalPoint>().OrderBy(p => p.At).ToList();
        return new FuelBoard
        {
            Rates = RatesOf(refuels),
            Months = MonthsOf(refuels),
            Intervals = Shown(points),
            IntervalCount = points.Count,
            TopDeviations = [.. points.Where(p => p.ExcessLitres > 0 && !p.Estimated).OrderByDescending(p => p.ExcessLitres).Take(TopCount)],
            Heat = HeatOf(refuels),
        };
    }

    private static IReadOnlyList<IntervalPoint> Shown(List<IntervalPoint> points) =>
        points.Count <= MostPoints
            ? [.. points]
            : [.. points.OrderByDescending(p => p.Anomaly).ThenByDescending(p => p.At).Take(MostPoints).OrderBy(p => p.At)];

    private static IReadOnlyList<TypeRate> RatesOf(IEnumerable<BoardRefuel> refuels) =>
    [
        .. refuels.Where(r => r.Judged?.Interval.Rate is not null && r.MeterKind is not null)
            .GroupBy(r => (r.Refuel.AssetType, Kind: r.MeterKind!))
            .OrderBy(g => g.Key.AssetType, StringComparer.Ordinal).ThenBy(g => g.Key.Kind, StringComparer.Ordinal)
            .Select(g =>
            {
                var litres = g.Sum(r => r.Refuel.Litres);
                var usage = g.Sum(r => r.Judged!.Interval.Usage!.Value);
                return new TypeRate { AssetType = g.Key.AssetType, MeterKind = g.Key.Kind, Litres = litres, Usage = usage, Rate = Math.Round(litres / usage, 3) };
            }),
    ];

    private static IReadOnlyList<MonthLitres> MonthsOf(IEnumerable<BoardRefuel> refuels) =>
    [
        .. refuels.GroupBy(r => new DateOnly(r.Day.Year, r.Day.Month, 1))
            .OrderBy(g => g.Key)
            .Select(g => new MonthLitres { Month = g.Key, Litres = g.Sum(r => r.Refuel.Litres), Refuels = g.Count() }),
    ];

    private static IReadOnlyList<HeatCell> HeatOf(IEnumerable<BoardRefuel> refuels) =>
    [
        .. refuels.GroupBy(r => (r.Day, r.Refuel.AssetId))
            .OrderBy(g => g.Key.Day).ThenBy(g => g.First().AssetCode, StringComparer.Ordinal)
            .Select(g => new HeatCell
            {
                Day = g.Key.Day,
                AssetId = g.Key.AssetId,
                AssetCode = g.First().AssetCode,
                Litres = g.Sum(r => r.Refuel.Litres),
                Anomaly = g.Any(r => r.Judged?.IsAnomaly == true),
            }),
    ];

    private static IntervalPoint? Point(BoardRefuel found)
    {
        if (found is not { Judged: { Interval: { Rate: { } rate, Usage: { } usage } interval } judged, MeterKind: { } kind, PreviousStorageId: { } before })
        {
            return null;
        }

        var usual = judged.Baseline?.Median;
        return new IntervalPoint
        {
            AssetId = found.Refuel.AssetId,
            AssetCode = found.AssetCode,
            DispenseId = interval.Current.Id,
            StorageId = found.StorageId,
            PreviousDispenseId = interval.Previous.Id,
            PreviousStorageId = before,
            At = interval.Current.At,
            Litres = interval.Current.Litres,
            Usage = usage,
            MeterKind = kind,
            Rate = Math.Round(rate, 3),
            Usual = usual is { } median ? Math.Round(median, 3) : null,
            ExcessLitres = usual is { } expected ? Math.Round(Math.Max(0m, (rate - expected) * usage), 2) : null,
            Estimated = interval.Estimated,
            Anomaly = judged.IsAnomaly,
        };
    }
}
