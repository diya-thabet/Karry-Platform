using Karry.BuildingBlocks.Entitlements;
using Karry.Modules.Notifications.Application;
using Karry.SharedKernel.Entitlements;

namespace Karry.Modules.Notifications.Infrastructure;

/// <summary>The SMS and WhatsApp messages sent this month, for the plan page and Billing (US-P3-NOT-01 AC2).</summary>
internal sealed class MessagesThisMonth(INotificationStore store, TimeProvider clock) : IUsageSource
{
    public string Metric => Metrics.Messages;

    public async Task<long> CountAsync(CancellationToken cancellationToken) =>
        await store.MessagesSentSinceAsync(PhoneQuota.MonthStart(clock.GetUtcNow()), cancellationToken).ConfigureAwait(false);
}
