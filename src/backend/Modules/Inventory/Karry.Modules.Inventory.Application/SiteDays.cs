using Karry.Modules.Inventory.Domain;
using Karry.Modules.Organization.Contracts;
using NodaTime;

namespace Karry.Modules.Inventory.Application;

/// <summary>Which day it was in a store, on its site's clock.</summary>
public sealed class SiteDays(ISiteDirectory sites)
{
    public async Task<DateOnly> DayOfAsync(Warehouse store, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var site = await sites.FindAsync(store.SiteId, cancellationToken).ConfigureAwait(false);
        var date = Instant.FromDateTimeOffset(at).InZone(DateTimeZoneProviders.Tzdb.GetZoneOrNull(site?.TimeZone ?? "UTC") ?? DateTimeZone.Utc).Date;
        return new DateOnly(date.Year, date.Month, date.Day);
    }
}
