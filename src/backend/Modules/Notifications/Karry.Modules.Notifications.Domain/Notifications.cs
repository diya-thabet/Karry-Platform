using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Notifications.Domain;

public readonly record struct NotificationId(Guid Value) : IEntityId<NotificationId>
{
    /// <summary>UUIDv7 order is creation order: the list pages by it, newest first.</summary>
    public static bool operator <(NotificationId left, NotificationId right) => left.Value.CompareTo(right.Value) < 0;

    public static bool operator >(NotificationId left, NotificationId right) => left.Value.CompareTo(right.Value) > 0;

    public static bool operator <=(NotificationId left, NotificationId right) => left.Value.CompareTo(right.Value) <= 0;

    public static bool operator >=(NotificationId left, NotificationId right) => left.Value.CompareTo(right.Value) >= 0;

    public static NotificationId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>What a notice says: the event it comes from, its type and the values its words name, where it opens and its site.</summary>
public sealed record NoticeContent(Guid SourceEventId, string Type, IReadOnlyDictionary<string, string> Parameters, string Link, Guid? SiteId);

/// <summary>
/// One notice for one person (ADR-0039 §1): its type, the values its words name, where it opens, when it came and
/// when the person read it. Not a business fact: not ledgered, deleted after 90 days.
/// </summary>
public sealed class Notification : ITenantOwned
{
    private Notification()
    {
    }

    public NotificationId Id { get; private set; }

    public TenantId TenantId { get; private set; }

    /// <summary>The person (an Identity user) the notice is for.</summary>
    public Guid RecipientId { get; private set; }

    public string Type { get; private set; } = null!;

    public IReadOnlyDictionary<string, string> Parameters { get; private set; } = new Dictionary<string, string>();

    public string Link { get; private set; } = null!;

    public Guid? SiteId { get; private set; }

    /// <summary>The domain event the notice comes from: one notice per event and person.</summary>
    public Guid SourceEventId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ReadAt { get; private set; }

    public static Notification For(TimeProvider clock, TenantId tenant, Guid recipient, NoticeContent content)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(content);
        return new Notification
        {
            Id = EntityId.New<NotificationId>(clock),
            TenantId = tenant,
            RecipientId = recipient,
            Type = content.Type,
            Parameters = content.Parameters,
            Link = content.Link,
            SiteId = content.SiteId,
            SourceEventId = content.SourceEventId,
            CreatedAt = clock.GetUtcNow(),
        };
    }

    /// <summary>Marks the notice read once; reading it again changes nothing.</summary>
    public void MarkRead(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ReadAt ??= clock.GetUtcNow();
    }
}
