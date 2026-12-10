using System.Globalization;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Integrity.Domain;

/// <summary>What a company may set (ADR-0036 §1), shared by the settings and their reading.</summary>
public static class RuleSettingRules
{
    public static readonly Error UnknownRule = Error.NotFound("integrity.rule_not_found", "No such rule.");

    public static readonly Error Locked = Error.Validation("integrity.rule_locked", "A security rule cannot be switched off.");

    public static Error UnknownThreshold(string name) => Error.Validation("integrity.threshold_unknown", $"The rule has no threshold {name}.");

    public static Error OutOfRange(ThresholdDefinition threshold)
    {
        ArgumentNullException.ThrowIfNull(threshold);
        return Error.Validation(
            "integrity.threshold_invalid",
            string.Create(CultureInfo.InvariantCulture, $"{threshold.Name} is {threshold.Min} to {threshold.Max} {threshold.Unit}, with at most {threshold.Decimals} decimals."));
    }

    /// <summary>The first thing wrong with the settings, or null.</summary>
    public static Error? Check(RuleDefinition rule, bool enabled, IReadOnlyDictionary<string, decimal> thresholds)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(thresholds);
        if (rule.Security && !enabled)
        {
            return Locked;
        }

        foreach (var (name, value) in thresholds)
        {
            var threshold = rule.Thresholds.SingleOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));
            if (threshold is null)
            {
                return UnknownThreshold(name);
            }

            if (!threshold.Accepts(value))
            {
                return OutOfRange(threshold);
            }
        }

        return null;
    }

    /// <summary>
    /// Every threshold of the rule: the value given, else the catalogue's default; a name the catalogue does not have is
    /// dropped.
    /// </summary>
    public static IReadOnlyDictionary<string, decimal> Effective(RuleDefinition rule, IReadOnlyDictionary<string, decimal>? thresholds)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return rule.Thresholds.ToDictionary(
            t => t.Name, t => thresholds is not null && thresholds.TryGetValue(t.Name, out var value) ? value : t.Default, StringComparer.Ordinal);
    }

    /// <summary>Whether the rule runs: a security rule always does, whatever is stored; without settings, every rule does.</summary>
    public static bool Runs(RuleDefinition rule, RuleSetting? setting)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return rule.Security || setting is null || setting.Enabled;
    }
}
