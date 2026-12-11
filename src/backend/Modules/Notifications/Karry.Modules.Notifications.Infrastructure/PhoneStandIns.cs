using Karry.Modules.Notifications.Application;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Karry.Modules.Notifications.Infrastructure;

/// <summary>Messaging settings (section <c>Notifications:Messaging</c>).</summary>
public sealed class MessagingOptions
{
    public const string Section = "Notifications:Messaging";

    /// <summary>Pretend to send (local and demo only). Off, and with no provider chosen, a message is not configured and fails.</summary>
    public bool Fake { get; set; }

    /// <summary>
    /// The secret a provider signs its status reports with (from the secrets store, 32 characters or more). Unset, the
    /// callback is closed.
    /// </summary>
    public string? CallbackSecret { get; set; }
}

/// <summary>
/// Stands where the SMS and WhatsApp providers will (ADR-0049 §1): with <see cref="MessagingOptions.Fake"/> it counts a
/// message as sent, so the whole path can be shown; otherwise it says none is configured. It never logs a number or a text.
/// </summary>
internal sealed partial class PhoneStandIn(IOptions<MessagingOptions> options, ILogger<PhoneStandIn> logger) : ISmsSender, IWhatsAppSender
{
    Task<PhoneOutcome> ISmsSender.SendAsync(PhoneMessage message, CancellationToken cancellationToken) => Pretend("sms");

    Task<PhoneOutcome> IWhatsAppSender.SendAsync(PhoneMessage message, CancellationToken cancellationToken) => Pretend("whatsapp");

    private Task<PhoneOutcome> Pretend(string channel)
    {
        if (!options.Value.Fake)
        {
            return Task.FromResult(PhoneOutcome.NotConfigured);
        }

        LogSent(logger, channel);
        return Task.FromResult(PhoneOutcome.Sent);
    }

    [LoggerMessage(EventId = 7604, Level = LogLevel.Information, Message = "A {Channel} message was accepted by the local stand-in")]
    private static partial void LogSent(ILogger logger, string channel);
}
