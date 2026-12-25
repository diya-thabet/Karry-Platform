using Karry.BuildingBlocks.Messaging;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Notifications.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Karry.Modules.Notifications.Application;

/// <summary>
/// Sends the current company's e-mails that are due (ADR-0039 §4): the address is looked up now (a person who left or
/// has none is given up), and each outcome is saved before the next send, so a crash never sends one twice.
/// </summary>
public sealed class EmailDeliveries(INotificationStore store, INoticeAudiences audiences, IEmailSender sender, TimeProvider clock)
{
    /// <summary>At most this many e-mails per company and run; the rest wait for the next minute.</summary>
    public const int BatchSize = 50;

    /// <summary>Sends what is due at <paramref name="now"/>; returns how many were sent.</summary>
    public async Task<int> SendDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var sent = 0;
        foreach (var delivery in await store.DueEmailsAsync(now, BatchSize, cancellationToken).ConfigureAwait(false))
        {
            if (await TrySendAsync(delivery, cancellationToken).ConfigureAwait(false))
            {
                sent++;
            }

            await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        }

        return sent;
    }

    /// <summary>One attempt, its outcome noted on the delivery; whether the e-mail was sent.</summary>
    private async Task<bool> TrySendAsync(EmailDelivery delivery, CancellationToken cancellationToken)
    {
        if (await audiences.ContactOfAsync(delivery.RecipientId, cancellationToken).ConfigureAwait(false) is not { } contact)
        {
            delivery.Failed(clock, "no_address", final: true);
            return false;
        }

        var message = new EmailMessage(contact.Email, contact.Name, delivery.Subject, delivery.Text);
        var outcome = await sender.SendAsync(message, cancellationToken).ConfigureAwait(false);
        if (outcome == EmailOutcome.Sent)
        {
            delivery.Sent(clock);
            return true;
        }

        delivery.Failed(clock, outcome == EmailOutcome.NotConfigured ? "not_configured" : "smtp_failed");
        return false;
    }
}

/// <summary>What a run of the e-mail deliveries did: e-mails sent, and companies whose run failed.</summary>
public sealed record EmailDeliveryRun(int Sent, int Failed);

/// <summary>Sends the due e-mails company by company (every minute, ADR-0039 §4); one company's failure does not stop the others.</summary>
public sealed partial class DeliverEmails(IServiceScopeFactory scopes, TimeProvider clock, ILogger<DeliverEmails> logger)
{
    public Task<EmailDeliveryRun> RunAsync(CancellationToken cancellationToken) => RunAtAsync(clock.GetUtcNow(), cancellationToken);

    public async Task<EmailDeliveryRun> RunAtAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var run = await scopes.ForEachCompanyAsync(
            services => services.GetRequiredService<EmailDeliveries>().SendDueAsync(now, cancellationToken),
            (exception, company) => LogFailed(logger, exception, company.Value),
            cancellationToken).ConfigureAwait(false);
        return new EmailDeliveryRun(run.Done, run.Failed);
    }

    [LoggerMessage(EventId = 7601, Level = LogLevel.Error, Message = "Sending the due e-mails of tenant {Tenant} failed")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid tenant);
}
