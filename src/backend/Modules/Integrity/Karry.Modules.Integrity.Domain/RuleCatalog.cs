
namespace Karry.Modules.Integrity.Domain;

/// <summary>The rules of P2.7 (and the weighbridge's from P3.2) with their default settings (ADR-0036 §1); security rules cannot be switched off.</summary>
public static class RuleCatalog
{
    public static IReadOnlyList<RuleDefinition> All { get; } =
    [
        new("RULE-FO-01", "high", false, []),
        new("RULE-FO-02", "high", false, [new("toleranceHours", 0.5m, new(0m, 4m, 1), "h")]),
        new("RULE-FO-03", "medium", false, [new("maxSkewMinutes", 10m, new(1m, 1440m, 0), "min")]),
        new("RULE-FO-04", "medium", false, [new("marginMetres", 200m, new(0m, 5000m, 0), "m")]),
        new("RULE-FO-05", "high", true, []),
        new("RULE-FO-06", "high", true, []),
        new("RULE-FO-07", "critical", true, []),
        new("RULE-FO-08", "low", false, [new("graceMinutes", 60m, new(15m, 720m, 0), "min")]),
        new("RULE-FO-09", "critical", true, []),
        new("RULE-FO-10", "high", true, []),
        new("RULE-FO-11", "critical", true, []),

        // P3.7: the weighbridge's rules on a ticket (US-P3-WB-04 AC1).
        new("RULE-WB-01", "medium", false, [new("tolerancePercent", 3m, new(0.5m, 50m, 1), "%")]),
        new("RULE-WB-02", "high", false, []),
        new("RULE-WB-03", "high", false, [new("minMinutes", 20m, new(1m, 240m, 0), "min")]),
        new("RULE-WB-04", "medium", false, [new("hoursMarginMinutes", 30m, new(0m, 240m, 0), "min")]),
        new("RULE-WB-05", "high", true, []),
        new("RULE-WB-06", "medium", false,
            [new("medianFactor", 2m, new(1m, 10m, 1), "×"), new("minReversals", 3m, new(1m, 100m, 0), "n"), new("windowDays", 30m, new(7m, 90m, 0), "d")]),
        new("RULE-WB-07", "medium", false, []),

        // P3.2: a truck created at the desk for a plate nobody knew, until someone verifies it (US-P3-SAL-04 AC2).
        new("RULE-WB-09", "low", false, []),

        // P3.10: a storage whose stock does not add up (US-P3-FUEL-04 AC3, ADR-0046 §3).
        new("RULE-FUEL-01", "medium", false, [new("variancePercent", 1m, new(0.1m, 20m, 1), "%")]),
        new("RULE-FUEL-02", "high", false, [new("marginPercent", 5m, new(0m, 50m, 1), "%")]),
        new("RULE-FUEL-03", "medium", false, [new("meterTolerance", 0.5m, new(0m, 1000m, 1), "h")]),
        new("RULE-FUEL-06", "high", false, [new("minUsage", 0.5m, new(0m, 24m, 1), "h")]),
        new("RULE-FUEL-07", "medium", false, [new("hoursMarginMinutes", 30m, new(0m, 240m, 0), "min")]),
        new("RULE-FUEL-08", "medium", false,
            [new("minRefuels", 3m, new(2m, 20m, 0), "n"), new("smallPercent", 25m, new(1m, 90m, 0), "%"), new("windowHours", 12m, new(1m, 48m, 0), "h")]),
        new("RULE-FUEL-04", "high", false, [new("varianceTolerancePercent", 0.5m, new(0.1m, 10m, 2), "%")]),
        new("RULE-FUEL-05", "high", false,
            [new("deviationPercent", 18m, new(5m, 200m, 0), "%"), new("estimatedDeviationPercent", 30m, new(5m, 300m, 0), "%"), new("robustZ", 3.5m, new(1m, 10m, 1), "n"), new("minIntervals", 8m, new(3m, 50m, 0), "n")]),
    ];

    public static RuleDefinition? Find(string rule) => All.SingleOrDefault(r => string.Equals(r.Code, rule, StringComparison.Ordinal));
}
