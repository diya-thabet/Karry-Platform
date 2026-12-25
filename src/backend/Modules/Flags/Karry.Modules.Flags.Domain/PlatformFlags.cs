using Karry.SharedKernel.Identity;

namespace Karry.Modules.Flags.Domain;

/// <summary>
/// The platform-wide value of a flag in this environment (each environment has its own database): the kill switch.
/// Platform data, changed by platform operators; every change is also a <see cref="PlatformFlagChange"/>.
/// </summary>
public sealed class PlatformFlag
{
    private PlatformFlag(string key) => Key = key;

    public string Key { get; private set; }

    public bool? Value { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    public string? ChangedBy { get; private set; }

    public static PlatformFlag For(string key) => new(key);

    /// <summary>Sets or removes the value; the history entry to add, or null when nothing changes.</summary>
    public PlatformFlagChange? Change(TimeProvider clock, bool? value, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Value == value && ChangedAt != default)
        {
            return null;
        }

        var change = new PlatformFlagChange(EntityId.New<TenantFlagId>(clock).Value, Key, ChangedAt == default ? null : Value, value, actor, clock.GetUtcNow());
        Value = value;
        ChangedAt = change.At;
        ChangedBy = actor;
        return change;
    }
}

/// <summary>
/// One change of a platform-wide flag value. Append-only (the database refuses UPDATE and DELETE): the audit of
/// platform changes until there is a platform ledger chain.
/// </summary>
public sealed record PlatformFlagChange(Guid Id, string Key, bool? Before, bool? After, string? Actor, DateTimeOffset At);
