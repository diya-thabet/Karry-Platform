using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Karry.Modules.Notifications.Contracts;
using Karry.Modules.Notifications.Domain;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Notifications.Application;

/// <summary>
/// A message that is given up goes by e-mail instead (TC-P3-NOT-001), and the company's administrators are told once a
/// month for each reason: the quota is spent, or messages could not be delivered. A person with no number is e-mailed
/// without troubling anyone.
/// </summary>
public sealed class PhoneFallback(INotificationStore store, NoticeDelivery notices, TimeProvider clock)
{
    public const string Kind = "fallback";

    public async Task QueueAsync(MessageDelivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        var key = $"{Kind}:{delivery.Key}";
        if (!await store.EmailQueuedAsync(key, cancellationToken).ConfigureAwait(false))
        {
            store.Add(EmailDelivery.Queue(clock, delivery.TenantId, new EmailDraft(delivery.RecipientId, Kind, key, "Karry · alerte / alert", delivery.Text)));
        }

        if (delivery.LastError != "no_number")
        {
            await TellAdministratorsAsync(delivery.TenantId, delivery.LastError == "over_quota" ? "over_quota" : "undelivered", cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task TellAdministratorsAsync(TenantId company, string reason, CancellationToken cancellationToken)
    {
        // The same company, month and reason give the same event, so each administrator hears of it once.
        var month = clock.GetUtcNow().ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var once = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{company.Value:N}:{month}:{reason}")).AsSpan(0, 16));
        var notice = new Notice(once, NoticeTypes.MessagesBlocked, new Dictionary<string, string>(StringComparer.Ordinal) { ["reason"] = reason }, "/settings/plan", null);
        await notices.DeliverAsync(company, notice, cancellationToken).ConfigureAwait(false);
    }
}
