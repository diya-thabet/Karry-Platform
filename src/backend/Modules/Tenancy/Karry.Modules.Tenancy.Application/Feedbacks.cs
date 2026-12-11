using System.Globalization;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Messaging;
using Karry.BuildingBlocks.Outbox;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Tenancy.Domain;
using Karry.SharedKernel.Results;
using Microsoft.Extensions.Options;

namespace Karry.Modules.Tenancy.Application;

public interface IFeedbackStore
{
    void Add(Feedback feedback);

    Task<Feedback?> FindAsync(FeedbackId id, CancellationToken cancellationToken);

    Task<int> CountSinceAsync(string? sender, DateTimeOffset from, CancellationToken cancellationToken);

    Task SaveAsync(CancellationToken cancellationToken);
}

/// <summary><c>Support</c>: where Karry's support reads messages. Unset, they are only kept in the company's data.</summary>
public sealed class SupportOptions
{
    public const string Section = "Support";

    public string? Inbox { get; set; }
}

/// <summary>What the person typed and what the app knew.</summary>
public sealed record NewFeedback(string? Message, FeedbackContext Context, string? ReplyTo);

/// <summary>Sends a person's message to support (US-P3-OPS-02 AC1).</summary>
public sealed class Feedbacks(IFeedbackStore store, ICallerAccess caller, ITenantContext tenant, TimeProvider clock)
{
    /// <summary>Messages one person may send in an hour.</summary>
    public const int PerHour = 10;

    private static readonly Error Empty = Error.Validation("tenancy.feedback_invalid", "Write a message of up to 4000 characters.");
    private static readonly Error TooMany = Error.BusinessRule("tenancy.feedback_too_many", "Too many messages in an hour: try again later.");

    public async Task<Result<Guid>> SendAsync(NewFeedback request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var message = request.Message?.Trim() ?? string.Empty;
        if (message.Length is 0 or > Feedback.MessageMaxLength)
        {
            return Empty;
        }

        if (await store.CountSinceAsync(caller.Subject, clock.GetUtcNow().AddHours(-1), cancellationToken).ConfigureAwait(false) >= PerHour)
        {
            return TooMany;
        }

        var context = new FeedbackContext(
            Cut(request.Context.Page, 200), Cut(request.Context.Reference, 100), Cut(request.Context.AppVersion, 40), Cut(request.Context.Device, 300));
        var current = tenant.Current ?? throw new InvalidOperationException("A message is from a company.");
        var feedback = Feedback.Send(clock, current, new FeedbackDraft(message, (caller.Subject, Cut(request.ReplyTo, 254)), context));
        store.Add(feedback);
        await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        return feedback.Id.Value;
    }

    /// <summary>What the app adds is trimmed to its column, never refused: the message matters more.</summary>
    private static string? Cut(string? value, int length) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim() is var text && text.Length > length ? text[..length] : value.Trim();
}

/// <summary>
/// The worker's side: the message by e-mail to the support inbox. A mail server that fails is retried by the outbox;
/// without an inbox or a mail server the message stays in the company's data.
/// </summary>
public sealed class FeedbackDelivery(
    IFeedbackStore store, ITenantSettingsStore companies, IEnumerable<IEmailSender> senders, IOptions<SupportOptions> options, TimeProvider clock)
    : IDomainEventSubscriber<FeedbackSent>
{
    public async Task HandleAsync(FeedbackSent domainEvent, DomainEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        if (Mailbox() is not var (inbox, sender))
        {
            return;
        }

        var feedback = await store.FindAsync(new FeedbackId(domainEvent.FeedbackId), cancellationToken).ConfigureAwait(false);
        if (feedback is not { DeliveredAt: null })
        {
            return;
        }

        var company = await companies.FindAsync(feedback.TenantId, cancellationToken).ConfigureAwait(false);
        var outcome = await sender.SendAsync(Mail(inbox, company?.Name, feedback), cancellationToken).ConfigureAwait(false);
        if (outcome == EmailOutcome.Failed)
        {
            throw new InvalidOperationException("The support message could not be sent yet.");
        }

        if (outcome == EmailOutcome.Sent)
        {
            feedback.Delivered(clock);
            await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Where to send and with what, or null when this environment has no support inbox or no mail.</summary>
    private (string Inbox, IEmailSender Sender)? Mailbox()
    {
        var inbox = options.Value.Inbox;
        var sender = senders.FirstOrDefault();
        if (sender is null)
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(inbox) ? null : (inbox, sender);
    }

    private static EmailMessage Mail(string inbox, string? company, Feedback feedback) => new(
        inbox,
        ToName: null,
        $"Karry support: {company}",
        string.Join('\n', [
            feedback.Message,
            string.Empty,
            $"Company: {company} ({feedback.TenantId.Value:D})",
            $"Reply to: {feedback.ReplyTo ?? "-"}",
            $"Screen: {feedback.Page ?? "-"}",
            $"Support reference: {feedback.Reference ?? "-"}",
            $"App version: {feedback.AppVersion ?? "-"}",
            $"Device: {feedback.Device ?? "not shared"}",
            $"Sent: {feedback.SentAt.ToString("O", CultureInfo.InvariantCulture)}",
        ]));
}
