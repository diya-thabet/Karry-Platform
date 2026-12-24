using Karry.Modules.Inventory.Domain;
using Karry.Modules.Organization.Contracts;
using NodaTime;

namespace Karry.Modules.Inventory.Application;

/// <summary>Whether the person who handed parts over keeps the store: a thing to look at, never a refusal (ADR-0059 §3).</summary>
public sealed class KeeperCheck(IStoreKeeperStore keepers, ISiteDirectory sites)
{
    /// <summary>Others kept the store that day, on its site's clock, and this person did not; false for a day the store named nobody.</summary>
    public async Task<bool> IsOutsiderAsync(Warehouse store, Guid person, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var duties = await keepers.ListAsync(store.Id, cancellationToken).ConfigureAwait(false);
        if (duties.Count == 0)
        {
            return false;
        }

        var site = await sites.FindAsync(store.SiteId, cancellationToken).ConfigureAwait(false);
        return StoreKeeper.IsOutsider(duties, person, DayOf(at, site?.TimeZone ?? "UTC"));
    }

    private static DateOnly DayOf(DateTimeOffset at, string timeZone)
    {
        var date = Instant.FromDateTimeOffset(at).InZone(DateTimeZoneProviders.Tzdb.GetZoneOrNull(timeZone) ?? DateTimeZone.Utc).Date;
        return new DateOnly(date.Year, date.Month, date.Day);
    }
}
