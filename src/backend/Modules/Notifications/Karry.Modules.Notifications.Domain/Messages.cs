using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Notifications.Domain;

public readonly record struct MessageDeliveryId(Guid Value) : IEntityId<MessageDeliveryId>
{
    public static MessageDeliveryId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>Who a phone message is for, on which channel, and what makes it the only one of its kind.</summary>
public sealed record PhoneMessageDraft(TenantId Tenant, Guid Recipient, string Channel, string Key);

/// <summary>
/// One SMS or WhatsApp message to one person and its attempts (US-P3-NOT-01, ADR-0049): a short alert with a link to the
/// portal, never a value. Deleted after 90 days with the notices.
/// </summary>
public sealed class MessageDelivery : OutgoingDelivery
{
    private MessageDelivery()
    {
    }

    public MessageDeliveryId Id { get; private set; }

    /// <summary><see cref="NoticeChannels.WhatsApp"/> or <see cref="NoticeChannels.Sms"/>.</summary>
    public string Channel { get; private set; } = null!;

    /// <summary>
    /// The provider's word on a message it accepted: it arrived, or it did not after all. Only a sent message moves, so
    /// a report repeated or late changes nothing (false).
    /// </summary>
    public bool Report(bool delivered)
    {
        if (Status != DeliveryStatus.Sent)
        {
            return false;
        }

        Status = delivered ? DeliveryStatus.Delivered : DeliveryStatus.Failed;
        LastError = delivered ? null : "provider_failed";
        return true;
    }

    public static MessageDelivery Queue(TimeProvider clock, PhoneMessageDraft draft, string text)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(draft);
        var now = clock.GetUtcNow();
        return new MessageDelivery
        {
            Id = EntityId.New<MessageDeliveryId>(clock),
            TenantId = draft.Tenant,
            RecipientId = draft.Recipient,
            Channel = draft.Channel,
            Key = draft.Key,
            Text = text,
            NextAttemptAt = now,
            CreatedAt = now,
        };
    }
}
