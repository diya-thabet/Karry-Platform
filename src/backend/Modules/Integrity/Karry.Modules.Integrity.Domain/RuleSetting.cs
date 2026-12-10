using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Integrity.Domain;

/// <summary>What a person sets a rule to: on or off, the thresholds they give, and who they are.</summary>
public sealed record RuleChange(bool Enabled, IReadOnlyDictionary<string, decimal> Thresholds, string? Actor);

public readonly record struct RuleSettingId(Guid Value) : IEntityId<RuleSettingId>
{
    public static RuleSettingId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

[EventType("integrity.rule_settings_changed.v1")]
[AuditSubject("integrity_rule_setting", nameof(SettingId))]
public sealed record RuleSettingsChanged(Guid SettingId, string Rule, bool Enabled, IReadOnlyDictionary<string, decimal> Thresholds, string? Actor) : DomainEvent;

/// <summary>
/// A company's settings of one rule (ADR-0036 §1): switched on or off and its thresholds; a rule without a row runs
/// with the catalogue's defaults. Every change is ledgered under the person who made it. A security rule cannot be
/// switched off (RULE-FO-05, 06, 07).
/// </summary>
public sealed class RuleSetting : AggregateRoot<RuleSettingId>, ITenantOwned
{
    private RuleSetting(RuleSettingId id)
        : base(id)
    {
    }

    // EF Core
    private RuleSetting()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public string Rule { get; private set; } = null!;

    public bool Enabled { get; private set; }

    /// <summary>Every threshold of the rule, as last set (<see cref="RuleSettingRules.Effective"/> fills one the catalogue added since).</summary>
    public IReadOnlyDictionary<string, decimal> Thresholds { get; private set; } = new Dictionary<string, decimal>();

    public DateTimeOffset ChangedAt { get; private set; }

    public string? ChangedBy { get; private set; }

    /// <summary>The row version (<c>xmin</c>, H-C1).</summary>
    public uint Version { get; private set; }

    public static Result<RuleSetting> Create(TimeProvider clock, TenantId tenant, RuleDefinition rule, RuleChange change)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var setting = new RuleSetting(EntityId.New<RuleSettingId>(clock)) { TenantId = tenant, Rule = rule.Code };
        var changed = setting.Apply(clock, rule, change, always: true);
        return changed.IsSuccess ? setting : changed.Error;
    }

    /// <summary>
    /// Applies the new settings; a threshold not given keeps its value. False when nothing changes (nothing is ledgered).
    /// </summary>
    public Result<bool> Change(TimeProvider clock, RuleDefinition rule, RuleChange change) => Apply(clock, rule, change, always: false);

    private Result<bool> Apply(TimeProvider clock, RuleDefinition rule, RuleChange change, bool always)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(change);
        var (enabled, thresholds, actor) = change;
        ArgumentNullException.ThrowIfNull(thresholds);
        if (RuleSettingRules.Check(rule, enabled, thresholds) is { } invalid)
        {
            return invalid;
        }

        var current = RuleSettingRules.Effective(rule, Thresholds);
        var values = RuleSettingRules.Effective(rule, current.ToDictionary(c => c.Key, c => thresholds.TryGetValue(c.Key, out var v) ? v : c.Value, StringComparer.Ordinal));
        if (!always && Unchanged(enabled, values))
        {
            return false;
        }

        var at = clock.GetUtcNow();
        (Enabled, Thresholds, ChangedAt, ChangedBy) = (enabled, values, at, actor);
        Raise(new RuleSettingsChanged(Id.Value, Rule, enabled, values, actor) { OccurredAt = at });
        return true;
    }

    private bool Unchanged(bool enabled, IReadOnlyDictionary<string, decimal> values) => Enabled == enabled && SameThresholds(values);

    private bool SameThresholds(IReadOnlyDictionary<string, decimal> values) =>
        values.Count == Thresholds.Count && values.All(v => Thresholds.TryGetValue(v.Key, out var x) && x == v.Value);
}
