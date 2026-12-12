using System.Globalization;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Fuel.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Fuel.Infrastructure;

/// <summary>A machine's latest refuel as the field app keeps it: <c>id</c> is the machine's, amounts are decimal strings.</summary>
public sealed record LastRefuelSyncRow(Guid Id, DateTimeOffset At, string Litres, Guid? MeterId, string? MeterReading);

/// <summary>
/// The <c>lastRefuels</c> collection of the tablet's pull (US-P3-FUEL-03 AC1): for each machine refuelled on the tablet's
/// site, its latest refuel by the time it was made (not by the time it arrived), so the attendant compares the meter in
/// front of them with the last one seen. A refuel made on another site is not here, as shift readings are not either. A
/// snapshot holds every such machine; a delta, the machines with a refuel received since the cursor.
/// </summary>
internal sealed class LastRefuelsSync(FuelDbContext db) : ISyncSource
{
    public const string Collection = "lastRefuels";

    public async Task<IReadOnlyList<SyncDelta>> ChangesAsync(SyncScope scope, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var here = db.Dispenses.AsNoTracking().Where(d => d.SiteId == scope.SiteId);
        if (since is { } from)
        {
            var changed = here.Where(d => d.ReceivedAt >= from).Select(d => d.AssetId);
            here = here.Where(d => changed.Contains(d.AssetId));
        }

        var latest = await here
            .GroupBy(d => d.AssetId)
            .Select(refuels => refuels.OrderByDescending(d => d.At).ThenByDescending(d => d.Id).First())
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [new SyncDelta(Collection, [.. latest.OrderBy(d => d.AssetId).Select(Row)], [])];
    }

    private static LastRefuelSyncRow Row(FuelDispense d) =>
        new(d.AssetId, d.At, Text(d.Litres), d.MeterId, d.MeterReading is { } reading ? Text(reading) : null);

    private static string Text(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
