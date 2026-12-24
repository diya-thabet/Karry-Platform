using Karry.Modules.Inventory.Domain;

namespace Karry.Modules.Inventory.Application;

/// <summary>Whether the person who signed at a store keeps it: a thing to look at, never a refusal (ADR-0059 §3).</summary>
public sealed class KeeperCheck(IStoreKeeperStore keepers, SiteDays days)
{
    /// <summary>Others kept the store that day, on its site's clock, and this person did not; false for a day the store named nobody.</summary>
    public async Task<bool> IsOutsiderAsync(Warehouse store, Guid person, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var duties = await keepers.ListAsync(store.Id, cancellationToken).ConfigureAwait(false);
        return duties.Count > 0 && StoreKeeper.IsOutsider(duties, person, await days.DayOfAsync(store, at, cancellationToken).ConfigureAwait(false));
    }
}
