namespace Karry.Modules.Fuel.Domain;

/// <summary>A refuel as consumption sees it (US-P3-FUEL-06): which machine, when, how much, and what its meter read then.</summary>
public sealed record Refuel
{
    public required Guid Id { get; init; }

    public required Guid AssetId { get; init; }

    /// <summary>The machine's type: what a new machine is compared with.</summary>
    public required string AssetType { get; init; }

    public required DateTimeOffset At { get; init; }

    public required decimal Litres { get; init; }

    public Guid? MeterId { get; init; }

    public decimal? MeterReading { get; init; }
}

/// <summary>
/// What a machine burnt between two refuels: the later one tops up what the interval used. There is no usage when a
/// reading is missing or the meter changed, and no rate when the meter did not advance (RULE-FUEL-06's business).
/// </summary>
public sealed record ConsumptionInterval(Refuel Previous, Refuel Current)
{
    public decimal? Usage => Current.MeterId == Previous.MeterId && Current.MeterReading is { } now && Previous.MeterReading is { } before
        ? now - before
        : null;

    /// <summary>Litres per hour (or per kilometre).</summary>
    public decimal? Rate => Usage is > 0 and var usage ? Current.Litres / usage : null;
}

/// <summary>What a rate is compared with: the median of earlier rates, and their median absolute deviation.</summary>
public sealed record Baseline
{
    /// <summary><c>asset</c> (the machine's own history) or <c>type</c> (all machines of its type).</summary>
    public required string Source { get; init; }

    public required decimal Median { get; init; }

    /// <summary>Never below 1 % of the median: a very regular machine does not make every wobble an outlier.</summary>
    public required decimal Mad { get; init; }

    public required int Samples { get; init; }

    /// <summary>The share by which a rate is above (or below) the median: 0.25 is 25 % more.</summary>
    public decimal DeviationOf(decimal rate) => (rate - Median) / Median;

    /// <summary>The robust z-score: the distance from the median in spreads that outliers do not stretch.</summary>
    public decimal ScoreOf(decimal rate) => 0.6745m * (rate - Median) / Mad;
}

/// <summary>When a rate is an anomaly (RULE-FUEL-05): beyond both limits, against a baseline of enough intervals.</summary>
public sealed record AnomalyLimits
{
    /// <summary>The share above the median, as a fraction: 0.18 is 18 %.</summary>
    public required decimal Deviation { get; init; }

    public required decimal Score { get; init; }

    public required int MinimumSamples { get; init; }

    /// <summary>The most recent intervals a baseline looks back on.</summary>
    public int Window { get; init; } = 20;
}

/// <summary>An interval with what it was compared with (none until enough earlier intervals exist) and the verdict.</summary>
public sealed record IntervalAssessment
{
    public required ConsumptionInterval Interval { get; init; }

    public Baseline? Baseline { get; init; }

    public bool IsAnomaly { get; init; }
}

/// <summary>
/// Consumption and its anomalies, a pure function of the refuels (ADR-0047). Each interval is judged only against the
/// intervals before it: the machine's own when there are enough, else those of its type. Median and MAD resist the one
/// theft or mistyped refuel that would drag a mean.
/// </summary>
public static class Consumption
{
    private const decimal LowestSpread = 0.01m;

    /// <summary>Every interval in time order. Refuels at the same instant keep the order they are given in.</summary>
    public static IReadOnlyList<IntervalAssessment> Assess(IEnumerable<Refuel> refuels, AnomalyLimits limits)
    {
        ArgumentNullException.ThrowIfNull(refuels);
        ArgumentNullException.ThrowIfNull(limits);
        var intervals = refuels.OrderBy(r => r.At)
            .GroupBy(r => r.AssetId)
            .SelectMany(machine => machine.Zip(machine.Skip(1), (previous, current) => new ConsumptionInterval(previous, current)))
            .OrderBy(i => i.Current.At);
        var history = new History(limits);
        var assessed = new List<IntervalAssessment>();
        foreach (var interval in intervals)
        {
            assessed.Add(history.Judge(interval));
        }

        return assessed;
    }

    /// <summary>The rates seen so far, per machine and per type.</summary>
    private sealed class History(AnomalyLimits limits)
    {
        private readonly Dictionary<Guid, List<decimal>> assets = [];
        private readonly Dictionary<string, List<decimal>> types = new(StringComparer.Ordinal);

        public IntervalAssessment Judge(ConsumptionInterval interval)
        {
            if (interval.Rate is not { } rate)
            {
                return new IntervalAssessment { Interval = interval };
            }

            var own = RatesOf(assets, interval.Current.AssetId);
            var type = RatesOf(types, interval.Current.AssetType);
            var baseline = own.Count >= limits.MinimumSamples ? BaselineOf("asset", own) : BaselineOf("type", type);
            own.Add(rate);
            type.Add(rate);
            return new IntervalAssessment
            {
                Interval = interval,
                Baseline = baseline,
                IsAnomaly = baseline is not null && baseline.DeviationOf(rate) > limits.Deviation && baseline.ScoreOf(rate) > limits.Score,
            };
        }

        private static List<decimal> RatesOf<TKey>(Dictionary<TKey, List<decimal>> rates, TKey key)
            where TKey : notnull
        {
            if (!rates.TryGetValue(key, out var held))
            {
                rates[key] = held = [];
            }

            return held;
        }

        private Baseline? BaselineOf(string source, List<decimal> rates)
        {
            var sample = rates.TakeLast(limits.Window).ToList();
            if (sample.Count < limits.MinimumSamples)
            {
                return null;
            }

            var median = Median(sample);
            var spread = Math.Max(Median([.. sample.Select(r => Math.Abs(r - median))]), median * LowestSpread);
            return new Baseline { Source = source, Median = median, Mad = spread, Samples = sample.Count };
        }

        private static decimal Median(List<decimal> values)
        {
            var ordered = values.Order().ToList();
            var middle = ordered.Count / 2;
            return ordered.Count % 2 == 1 ? ordered[middle] : (ordered[middle - 1] + ordered[middle]) / 2;
        }
    }
}
