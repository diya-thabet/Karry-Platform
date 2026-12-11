using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Tenancy;
using Karry.SharedKernel.Entitlements;

namespace Karry.Modules.Notifications.Application;

/// <summary>
/// The company's monthly messages (ADR-0049 §2): the plan's <see cref="Limits.MessagesPerMonth"/> against those sent in
/// the calendar month (UTC). A plan without the limit, or a host without Billing, limits nothing (ADR-0023).
/// </summary>
public sealed class PhoneQuota(INotificationStore store, IEnumerable<IEntitlementResolver> entitlements, ITenantContext tenant)
{
    public async Task<bool> SpentAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (entitlements.FirstOrDefault() is not { } resolver || tenant.Current is not { } company)
        {
            return false;
        }

        var plan = await resolver.ResolveAsync(company, cancellationToken).ConfigureAwait(false);
        return plan.TotalLimit(Limits.MessagesPerMonth) is { } limit
            && await store.MessagesSentSinceAsync(MonthStart(now), cancellationToken).ConfigureAwait(false) >= limit;
    }

    /// <summary>The first instant of the month <paramref name="now"/> is in, in UTC.</summary>
    public static DateTimeOffset MonthStart(DateTimeOffset now)
    {
        var utc = now.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero);
    }
}
