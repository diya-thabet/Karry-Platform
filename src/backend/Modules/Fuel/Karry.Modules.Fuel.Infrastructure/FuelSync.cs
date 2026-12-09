using System.Globalization;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Fuel.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Fuel.Infrastructure;

/// <summary>A tank or bowser as the field app keeps it: lower-case <c>kind</c> and <c>product</c>, <c>active</c> only.</summary>
public sealed record StorageSyncRow(Guid Id, string Code, string Kind, string Product, string Name, decimal CapacityLitres);

/// <summary>A calibration table of a storage: its points as pairs of <c>[dipCm, litres]</c> strings, so decimals survive exactly.</summary>
public sealed record CalibrationSyncRow(Guid Id, Guid StorageId, int Number, string EffectiveFrom, IReadOnlyList<string[]> Points);

/// <summary>
/// The active tanks and bowsers of the tablet's site and their calibration tables (P3.9, ADR-0046): the tablet shows
/// a dip in litres at once, the server stays the reader of record. A storage archived is sent as a remove, with its
/// tables; a table never changes, so it comes with its storage's first appearance or when it is added.
/// </summary>
internal sealed class FuelSync(FuelDbContext db) : ISyncSource
{
    public async Task<IReadOnlyList<SyncDelta>> ChangesAsync(SyncScope scope, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var site = scope.SiteId;
        var storages = await db.Storages.AsNoTracking()
            .Where(s => since == null ? s.SiteId == site && s.Status == StorageStatus.Active : s.ChangedAt >= since)
            .OrderBy(s => s.Code)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var inScope = storages.Where(s => s.SiteId == site && s.Status == StorageStatus.Active).ToList();
        var leaving = storages.Except(inScope).Select(s => s.Id).ToList();
        var coming = inScope.Select(s => s.Id).ToList();
        var tables = await db.Calibrations.AsNoTracking()
            .Where(c => since == null ? coming.Contains(c.StorageId) : c.CreatedAt >= since || coming.Contains(c.StorageId) || leaving.Contains(c.StorageId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var kept = await ActiveHereAsync(site, tables.Select(t => t.StorageId).Distinct().ToList(), cancellationToken).ConfigureAwait(false);
        var keep = tables.Where(t => kept.Contains(t.StorageId)).OrderBy(t => t.StorageId.Value).ThenBy(t => t.Number).ToList();
        return
        [
            new SyncDelta("fuelStorages", [.. inScope.Select(Row)], [.. leaving.Select(id => id.Value)]),
            new SyncDelta("fuelCalibrations", [.. keep.Select(Row)], [.. tables.Except(keep).Select(t => t.Id.Value)]),
        ];
    }

    /// <summary>Which of the storages are active on the site (a table of any other is dropped).</summary>
    private async Task<HashSet<StorageId>> ActiveHereAsync(Guid site, IReadOnlyList<StorageId> ids, CancellationToken cancellationToken) =>
        [.. await db.Storages.AsNoTracking().Where(s => ids.Contains(s.Id) && s.SiteId == site && s.Status == StorageStatus.Active).Select(s => s.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false)];

    private static StorageSyncRow Row(FuelStorage s) =>
        new(s.Id.Value, s.Code, s.Kind.ToString().ToLowerInvariant(), s.Product.ToString().ToLowerInvariant(), s.Name, s.CapacityLitres);

    private static CalibrationSyncRow Row(CalibrationVersion c) => new(
        c.Id.Value, c.StorageId.Value, c.Number, c.EffectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        [.. c.Points.Select(p => new[] { p.DipCm.ToString(CultureInfo.InvariantCulture), p.Litres.ToString(CultureInfo.InvariantCulture) })]);
}
