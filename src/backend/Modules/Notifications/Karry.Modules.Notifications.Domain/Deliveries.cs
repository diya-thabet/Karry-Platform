using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Notifications.Domain;

public readonly record struct EmailDeliveryId(Guid Value) : IEntityId<EmailDeliveryId>
{
    public static EmailDeliveryId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>
/// An e-mail to queue: the person, what it is (<c>digest</c>), the key that keeps it from being queued twice, and its words.
/// </summary>
public sealed record EmailDraft(Guid Recipient, string Kind, string Key, string Subject, string Text);

/// <summary>
/// One e-mail to one person and its attempts (ADR-0039 §4). The text is counts and links only, never an entry's values.
/// Deleted after 90 days with the notices.
/// </summary>
public sealed class EmailDelivery : OutgoingDelivery
{
    private EmailDelivery()
    {
    }

    public EmailDeliveryId Id { get; private set; }

    /// <summary>What the e-mail is (<c>digest</c>).</summary>
    public string Kind { get; private set; } = null!;

    public string Subject { get; private set; } = null!;

    public static EmailDelivery Queue(TimeProvider clock, TenantId tenant, EmailDraft draft)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(draft);
        var now = clock.GetUtcNow();
        return new EmailDelivery
        {
            Id = EntityId.New<EmailDeliveryId>(clock),
            TenantId = tenant,
            RecipientId = draft.Recipient,
            Kind = draft.Kind,
            Key = draft.Key,
            Subject = draft.Subject,
            Text = draft.Text,
            NextAttemptAt = now,
            CreatedAt = now,
        };
    }
}
