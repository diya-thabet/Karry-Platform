using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Notifications.Domain;

public readonly record struct NoticeRuleSettingId(Guid Value) : IEntityId<NoticeRuleSettingId>
{
    public static NoticeRuleSettingId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>A company switched a notice rule on or off (ADR-0039 §2): ledgered, with who did it.</summary>
[EventType("notifications.rule_switched.v1")]
[AuditSubject("notice_rule", nameof(Type))]
public sealed record NoticeRuleSwitched(string Type, bool Enabled, string? Actor) : DomainEvent;

/// <summary>
/// A company's switch of one default rule (ADR-0039 §2): with no row the rule is on. Switching it off stops new notices
/// of that type for everyone in the company; those already delivered stay.
/// </summary>
public sealed class NoticeRuleSetting : AggregateRoot<NoticeRuleSettingId>, ITenantOwned
{
    private NoticeRuleSetting(NoticeRuleSettingId id)
        : base(id)
    {
    }

    // EF Core
    private NoticeRuleSetting()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public string Type { get; private set; } = null!;

    public bool Enabled { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    public string? ChangedBy { get; private set; }

    public static NoticeRuleSetting For(TimeProvider clock, TenantId tenant, string type)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return new NoticeRuleSetting(EntityId.New<NoticeRuleSettingId>(clock)) { TenantId = tenant, Type = type, Enabled = true, ChangedAt = clock.GetUtcNow() };
    }

    /// <summary>Switches the rule; returns false (and records nothing) when it already is that way.</summary>
    public bool Switch(TimeProvider clock, bool enabled, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Enabled == enabled)
        {
            return false;
        }

        Enabled = enabled;
        ChangedAt = clock.GetUtcNow();
        ChangedBy = actor;
        Raise(new NoticeRuleSwitched(Type, enabled, actor) { OccurredAt = ChangedAt });
        return true;
    }
}
