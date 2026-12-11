using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Notifications.Domain;

public readonly record struct EmailDeliveryId(Guid Value) : IEntityId<EmailDeliveryId>
{
    public static EmailDeliveryId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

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

    public static EmailDelivery Queue(TimeProvider clock, TenantId tenant, Guid recipient, string kind, string key, string subject, string text)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var now = clock.GetUtcNow();
        return new EmailDelivery
        {
            Id = EntityId.New<EmailDeliveryId>(clock),
            TenantId = tenant,
            RecipientId = recipient,
            Kind = kind,
            Key = key,
            Subject = subject,
            Text = text,
            NextAttemptAt = now,
            CreatedAt = now,
        };
    }
}
