
namespace Karry.Modules.Integrity.Domain;

/// <summary>What a company may set a threshold to: from the least to the most, with so many decimals.</summary>
public sealed record ThresholdRange(decimal Min, decimal Max, int Decimals);

/// <summary>
/// A rule's threshold: its default (detection-rules.md), the range a company may set it to, how many decimals it takes
/// and its unit (explicit units: <c>h</c>, <c>min</c>, <c>m</c>).
/// </summary>
public sealed record ThresholdDefinition(string Name, decimal Default, ThresholdRange Range, string Unit)
{
    public decimal Min => Range.Min;

    public decimal Max => Range.Max;

    public int Decimals => Range.Decimals;

    /// <summary>Within the range, with no more decimals than the threshold takes.</summary>
    public bool Accepts(decimal value) => value >= Min && value <= Max && decimal.Round(value, Decimals) == value;
}

/// <summary>A rule as the catalogue defines it (detection-rules.md): severity, whether it is a security rule, thresholds.</summary>
public sealed record RuleDefinition(string Code, string Severity, bool Security, IReadOnlyList<ThresholdDefinition> Thresholds)
{
    /// <summary>The catalogue's value of every threshold.</summary>
    public IReadOnlyDictionary<string, decimal> Defaults => Thresholds.ToDictionary(t => t.Name, t => t.Default, StringComparer.Ordinal);
}
