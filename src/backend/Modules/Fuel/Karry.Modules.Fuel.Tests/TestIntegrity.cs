using System.Collections.Concurrent;
using System.Data.Common;
using Karry.Modules.Integrity.Contracts;

namespace Karry.Modules.Fuel.Tests;

/// <summary>The integrity flags a fuel test host keeps instead of the Integrity module: every rule on with its default, each flag raised remembered.</summary>
public sealed class TestIntegrity : IIntegrityFlags
{
    private readonly ConcurrentQueue<(FlagSubject Subject, string Rule, Finding Finding)> raised = new();

    /// <summary>The catalogue's defaults of the rules the Fuel handlers read.</summary>
    private static readonly Dictionary<string, IReadOnlyDictionary<string, decimal>> Defaults = new(StringComparer.Ordinal)
    {
        ["RULE-FUEL-01"] = new Dictionary<string, decimal> { ["variancePercent"] = 1m },
        ["RULE-FUEL-02"] = new Dictionary<string, decimal> { ["marginPercent"] = 5m },
        ["RULE-FUEL-03"] = new Dictionary<string, decimal> { ["meterTolerance"] = 0.5m },
        ["RULE-FUEL-04"] = new Dictionary<string, decimal> { ["varianceTolerancePercent"] = 0.5m },
        ["RULE-FUEL-05"] = new Dictionary<string, decimal> { ["deviationPercent"] = 18m, ["estimatedDeviationPercent"] = 30m, ["robustZ"] = 3.5m, ["minIntervals"] = 8m },
        ["RULE-FUEL-06"] = new Dictionary<string, decimal> { ["minUsage"] = 0.5m },
        ["RULE-FUEL-07"] = new Dictionary<string, decimal> { ["hoursMarginMinutes"] = 30m },
        ["RULE-FUEL-08"] = new Dictionary<string, decimal> { ["minRefuels"] = 3m, ["smallPercent"] = 25m, ["windowHours"] = 12m },
    };

    private readonly ConcurrentDictionary<string, RuleSettings> settings = new(StringComparer.Ordinal);

    public IReadOnlyList<(FlagSubject Subject, string Rule, Finding Finding)> Raised => [.. raised];

    public void Set(string rule, bool enabled, IReadOnlyDictionary<string, decimal> thresholds) =>
        settings[rule] = new RuleSettings(rule, enabled, thresholds);

    public Task<RuleSettings> SettingsAsync(string rule, CancellationToken cancellationToken) =>
        Task.FromResult(settings.GetValueOrDefault(rule) ?? new RuleSettings(rule, true, Defaults.GetValueOrDefault(rule) ?? new Dictionary<string, decimal>()));

    public Task SyncAsync(
        DbConnection connection, DbTransaction transaction, RuleFindings found,
        CancellationToken cancellationToken)
    {
        foreach (var finding in found.Findings)
        {
            raised.Enqueue((found.Subject, found.Rule, finding));
        }

        return Task.CompletedTask;
    }
}
