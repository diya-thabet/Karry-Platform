using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Notifications.Domain;

/// <summary>A choice of a person: one channel, on or off, for one notice type.</summary>
public sealed record NoticeChoice(string Type, string Channel, bool Enabled);

/// <summary>
/// A person turned a channel off (or on again) for one notice type (ADR-0039 §2). Personal, not a business fact: not
/// ledgered. With no row the channel is on. The in-app centre cannot be turned off.
/// </summary>
public sealed class NoticePreference : ITenantOwned
{
    private NoticePreference()
    {
    }

    public TenantId TenantId { get; private set; }

    public Guid UserId { get; private set; }

    public string Type { get; private set; } = null!;

    public string Channel { get; private set; } = null!;

    public bool Enabled { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    public static NoticePreference For(TimeProvider clock, TenantId tenant, Guid user, NoticeChoice choice)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(choice);
        return new NoticePreference { TenantId = tenant, UserId = user, Type = choice.Type, Channel = choice.Channel, Enabled = choice.Enabled, ChangedAt = clock.GetUtcNow() };
    }

    public void Set(TimeProvider clock, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(clock);
        Enabled = enabled;
        ChangedAt = clock.GetUtcNow();
    }
}
