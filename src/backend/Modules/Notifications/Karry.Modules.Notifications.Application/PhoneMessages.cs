using Karry.Modules.Identity.Contracts;
using Karry.Modules.Notifications.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Karry.Modules.Notifications.Application;

/// <summary>A message to a phone number in international form, by WhatsApp or SMS.</summary>
public sealed record PhoneMessage(string Channel, string Number, string Text);

public enum PhoneOutcome
{
    Sent = 0,
    NotConfigured = 1,
    Failed = 2,
}

/// <summary>An SMS provider (ADR-0049 §1): a local stand-in until the owner chooses one.</summary>
public interface ISmsSender
{
    Task<PhoneOutcome> SendAsync(PhoneMessage message, CancellationToken cancellationToken);
}

/// <summary>A WhatsApp provider (ADR-0049 §1): a local stand-in until the owner chooses one.</summary>
public interface IWhatsAppSender
{
    Task<PhoneOutcome> SendAsync(PhoneMessage message, CancellationToken cancellationToken);
}

/// <summary>The two ways to a phone.</summary>
public sealed record PhoneSenders(ISmsSender Sms, IWhatsAppSender WhatsApp)
{
    public Task<PhoneOutcome> SendAsync(PhoneMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        return message.Channel == NoticeChannels.Sms ? Sms.SendAsync(message, cancellationToken) : WhatsApp.SendAsync(message, cancellationToken);
    }
}

/// <summary>
/// Sends the current company's messages that are due: the number is looked up now (a person who left or has none is given
/// up), and each outcome is saved before the next send, so a crash never sends one twice.
/// </summary>
public sealed class PhoneDeliveries(INotificationStore store, INoticeAudiences audiences, PhoneSenders senders, TimeProvider clock)
{
    public const int BatchSize = 50;

    /// <summary>Sends what is due at <paramref name="now"/>; returns how many were sent.</summary>
    public async Task<int> SendDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var sent = 0;
        foreach (var delivery in await store.DueMessagesAsync(now, BatchSize, cancellationToken).ConfigureAwait(false))
        {
            await SendAsync(delivery, cancellationToken).ConfigureAwait(false);
            sent += delivery.Status == DeliveryStatus.Sent ? 1 : 0;
            await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        }

        return sent;
    }

    private async Task SendAsync(MessageDelivery delivery, CancellationToken cancellationToken)
    {
        if (await audiences.PhoneOfAsync(delivery.RecipientId, cancellationToken).ConfigureAwait(false) is not { } number)
        {
            delivery.Failed(clock, "no_number", final: true);
            return;
        }

        switch (await senders.SendAsync(new PhoneMessage(delivery.Channel, number, delivery.Text), cancellationToken).ConfigureAwait(false))
        {
            case PhoneOutcome.Sent:
                delivery.Sent(clock);
                break;
            case PhoneOutcome.NotConfigured:
                delivery.Failed(clock, "not_configured");
                break;
            default:
                delivery.Failed(clock, "provider_failed");
                break;
        }
    }
}

/// <summary>Sends the due phone messages company by company (every minute).</summary>
public sealed partial class DeliverPhoneMessages(IServiceScopeFactory scopes, TimeProvider clock, ILogger<DeliverPhoneMessages> logger)
{
    public Task<CompanyRun> RunAsync(CancellationToken cancellationToken) => RunAtAsync(clock.GetUtcNow(), cancellationToken);

    public Task<CompanyRun> RunAtAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        scopes.ForEachCompanyAsync(
            services => services.GetRequiredService<PhoneDeliveries>().SendDueAsync(now, cancellationToken),
            (exception, company) => LogFailed(logger, exception, company.Value),
            cancellationToken);

    [LoggerMessage(EventId = 7603, Level = LogLevel.Error, Message = "Sending the due phone messages of tenant {Tenant} failed")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid tenant);
}
