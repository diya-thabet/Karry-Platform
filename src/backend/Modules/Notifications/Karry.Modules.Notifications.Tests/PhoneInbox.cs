using System.Collections.Concurrent;
using Karry.Modules.Notifications.Application;

namespace Karry.Modules.Notifications.Tests;

/// <summary>The messages sent to phones, by number, with the channel each went by.</summary>
public sealed class PhoneInbox : ISmsSender, IWhatsAppSender
{
    public ConcurrentQueue<PhoneMessage> Received { get; } = new();

    Task<PhoneOutcome> ISmsSender.SendAsync(PhoneMessage message, CancellationToken cancellationToken) => Keep(message);

    Task<PhoneOutcome> IWhatsAppSender.SendAsync(PhoneMessage message, CancellationToken cancellationToken) => Keep(message);

    private Task<PhoneOutcome> Keep(PhoneMessage message)
    {
        Received.Enqueue(message);
        return Task.FromResult(PhoneOutcome.Sent);
    }
}
