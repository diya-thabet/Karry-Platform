using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Flags.Domain;

public readonly record struct TenantFlagId(Guid Value) : IEntityId<TenantFlagId>
{
    public static TenantFlagId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>A company's (or one of its users') flag value changed; <c>After</c> null: the override was removed.</summary>
[EventType("flags.tenant_flag_changed.v1")]
[AuditSubject("flag", nameof(Key))]
public sealed record TenantFlagChanged(string Key, string? Subject, bool? Before, bool? After, string? Actor) : DomainEvent;

/// <summary>
/// A flag override for one company, or for one of its users (<see cref="Subject"/>: the token subject; empty for the
/// whole company). Tenant-owned, so every change is in that company's ledger (TC-P1-PLT-009). A removed override keeps
/// its row with no value.
/// </summary>
public sealed class TenantFlag : AggregateRoot<TenantFlagId>, ITenantOwned
{
    public const int SubjectMaxLength = 255;

    private TenantFlag(TenantFlagId id)
        : base(id)
    {
    }

    public TenantId TenantId { get; private set; }

    public string Key { get; private set; } = null!;

    /// <summary>The user's token subject, or empty for the whole company.</summary>
    public string Subject { get; private set; } = null!;

    public bool? Value { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    /// <summary>A flag of the company, or of one of its users, with no value yet: its first <see cref="Change"/> is always one.</summary>
    public static Result<TenantFlag> Create(TimeProvider clock, TenantId tenant, string? key, string? subject)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return FlagRules.Validate(key, subject) is { } invalid
            ? invalid
            : new TenantFlag(EntityId.New<TenantFlagId>(clock)) { TenantId = tenant, Key = key!, Subject = subject?.Trim() ?? string.Empty };
    }

    /// <summary>Sets or removes the value; false when nothing changes (no ledger entry).</summary>
    public bool Change(TimeProvider clock, bool? value, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Value == value && ChangedAt != default)
        {
            return false;
        }

        var before = ChangedAt == default ? null : Value;
        Value = value;
        ChangedAt = clock.GetUtcNow();
        Raise(new TenantFlagChanged(Key, Subject.Length == 0 ? null : Subject, before, value, actor) { OccurredAt = ChangedAt });
        return true;
    }
}
