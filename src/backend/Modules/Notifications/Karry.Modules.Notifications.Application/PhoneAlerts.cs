using Karry.Modules.Identity.Contracts;
using Karry.Modules.Notifications.Contracts;
using Karry.Modules.Notifications.Domain;
using Karry.Modules.Tenancy.Contracts;

namespace Karry.Modules.Notifications.Application;

/// <summary>
/// Queues a critical notice for the phones of the people it reached (US-P3-NOT-01 AC2): WhatsApp, or SMS for a person who
/// turned WhatsApp off, or nothing for one who turned both off. The text names what happened and links to the portal,
/// never a value; in French then English.
/// </summary>
public sealed class PhoneAlerts(INotificationStore store, ITenantDirectory tenants, IAppAddresses addresses, TimeProvider clock)
{
    private static readonly Dictionary<string, (string French, string English)> Words = new(StringComparer.Ordinal)
    {
        [NoticeTypes.FraudSuspected] = ("soupçon de fraude", "fraud suspicion"),
        [NoticeTypes.TankVariance] = ("écart de stock de carburant", "fuel stock variance"),
        [NoticeTypes.AssetUnsafe] = ("engin déclaré dangereux", "machine declared unsafe"),
    };

    public async Task QueueAsync(PushAlert alert, IReadOnlyCollection<Guid> people, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(alert);
        ArgumentNullException.ThrowIfNull(people);
        if (!alert.Rule.Channels.Contains(NoticeChannels.WhatsApp) || await tenants.FindAsync(alert.Tenant, cancellationToken).ConfigureAwait(false) is not { } company)
        {
            return;
        }

        var (french, english) = Words[alert.Notice.Type];
        var link = new Uri(addresses.PortalFor(company.Slug), alert.Notice.Link);
        var text = $"Karry : {french} / {english}. {link}";
        foreach (var person in people)
        {
            if (await ChannelOfAsync(person, alert.Notice.Type, cancellationToken).ConfigureAwait(false) is { } channel)
            {
                var key = $"{alert.Notice.SourceEventId:N}:{person:N}";
                store.Add(MessageDelivery.Queue(clock, new PhoneMessageDraft(alert.Tenant, person, channel, key), text));
            }
        }
    }

    private async Task<string?> ChannelOfAsync(Guid person, string type, CancellationToken cancellationToken)
    {
        var off = (await store.PreferencesOfAsync(person, cancellationToken).ConfigureAwait(false))
            .Where(p => p.Type == type && !p.Enabled).Select(p => p.Channel).ToHashSet(StringComparer.Ordinal);
        string[] inOrder = [NoticeChannels.WhatsApp, NoticeChannels.Sms];
        return inOrder.FirstOrDefault(channel => !off.Contains(channel));
    }
}
