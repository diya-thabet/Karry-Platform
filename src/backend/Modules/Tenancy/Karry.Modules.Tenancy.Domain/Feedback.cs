using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Tenancy.Domain;

public readonly record struct FeedbackId(Guid Value) : IEntityId<FeedbackId>
{
    public static FeedbackId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>The ledger records that a message was sent, never its words (they can name people).</summary>
[EventType("tenancy.feedback_sent.v1")]
[AuditSubject("feedback", nameof(FeedbackId))]
public sealed record FeedbackSent(Guid FeedbackId, string? Actor) : DomainEvent;

/// <summary>
/// What the app knew when the person wrote: the screen, the support reference of the last error (the API's correlation
/// ID), its version, and the device only if the person agreed to send it.
/// </summary>
public sealed record FeedbackContext(string? Page, string? Reference, string? AppVersion, string? Device);

/// <summary>Who writes (their sign-in, and its e-mail so support can answer), what they wrote, and what the app knew.</summary>
public sealed record FeedbackDraft(string Message, (string? Subject, string? Email) Sender, FeedbackContext Context);

/// <summary>A message from a person of the company to Karry's support (US-P3-OPS-02).</summary>
public sealed class Feedback : AggregateRoot<FeedbackId>, ITenantOwned
{
    public const int MessageMaxLength = 4000;

    private Feedback(FeedbackId id, TenantId tenantId, string message)
        : base(id)
    {
        TenantId = tenantId;
        Message = message;
    }

    public TenantId TenantId { get; private set; }

    public string Message { get; private set; }

    public string? SentBy { get; private set; }

    /// <summary>The sender's e-mail from their sign-in, so support can answer.</summary>
    public string? ReplyTo { get; private set; }

    public string? Page { get; private set; }

    public string? Reference { get; private set; }

    public string? AppVersion { get; private set; }

    public string? Device { get; private set; }

    public DateTimeOffset SentAt { get; private set; }

    /// <summary>When the support inbox's mail server accepted it.</summary>
    public DateTimeOffset? DeliveredAt { get; private set; }

    public static Feedback Send(TimeProvider clock, TenantId tenant, FeedbackDraft draft)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.Message);
        var (message, sender, context) = draft;
        var feedback = new Feedback(new FeedbackId(Guid.CreateVersion7()), tenant, message)
        {
            SentBy = sender.Subject,
            ReplyTo = sender.Email,
            Page = context.Page,
            Reference = context.Reference,
            AppVersion = context.AppVersion,
            Device = context.Device,
            SentAt = clock.GetUtcNow(),
        };
        feedback.Raise(new FeedbackSent(feedback.Id.Value, sender.Subject) { OccurredAt = feedback.SentAt });
        return feedback;
    }

    public void Delivered(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        DeliveredAt = clock.GetUtcNow();
    }
}
