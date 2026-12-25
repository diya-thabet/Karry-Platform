using Karry.BuildingBlocks.Sync;
using Karry.Modules.Assets.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Assets.Infrastructure;

/// <summary>A machine as the field app keeps it (<c>@karry/offline</c> <c>AssetRow</c>): <see cref="LabelCode"/> is what its QR label encodes.</summary>
public sealed record AssetSyncRow
{
    public required Guid Id { get; init; }

    public required string Code { get; init; }

    public required string Name { get; init; }

    public required string Type { get; init; }

    public required Guid SiteId { get; init; }

    public required string Status { get; init; }

    public required string? Make { get; init; }

    public required string? Model { get; init; }

    public required string? SerialNumber { get; init; }

    public required string? Plate { get; init; }

    public required string LabelCode { get; init; }

    /// <summary>The machine's own fuel tank in litres; null when unknown.</summary>
    public decimal? FuelTankLitres { get; init; }
}

public sealed record MeterSyncRow
{
    public required Guid Id { get; init; }

    public required Guid AssetId { get; init; }

    public required string Kind { get; init; }

    public required string Unit { get; init; }

    public required string Status { get; init; }

    /// <summary>The meter's last reading as the office has it: shown when no shift has read the meter (W-8), never checked against.</summary>
    public OfficeReadingRow? Office { get; init; }
}

/// <summary>A reading as records write it ("990.0") and when it was read.</summary>
public sealed record OfficeReadingRow(string Value, DateTimeOffset At);

/// <summary>
/// The machines of the tablet's site and their meters (ADR-0028 §5). A machine moved to another site or disposed, and
/// the meters of such a machine or a replaced meter, are sent as removes; a meter changes with its machine.
/// </summary>
internal sealed class AssetsSync(AssetsDbContext db) : ISyncSource
{
    public async Task<IReadOnlyList<SyncDelta>> ChangesAsync(SyncScope scope, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var site = scope.SiteId;
        var assets = await db.Assets.AsNoTracking()
            .Where(a => since == null ? a.SiteId == site && a.Status != AssetStatus.Disposed : a.ChangedAt >= since)
            .OrderBy(a => a.Code)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var meters = await (
                from meter in db.Meters.AsNoTracking()
                join asset in db.Assets.AsNoTracking() on meter.AssetId equals asset.Id
                where since == null
                    ? asset.SiteId == site && asset.Status != AssetStatus.Disposed && meter.Status != MeterStatus.Replaced
                    : meter.ChangedAt >= since || asset.ChangedAt >= since
                select new { Meter = meter, InScope = asset.SiteId == site && asset.Status != AssetStatus.Disposed && meter.Status != MeterStatus.Replaced })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var inScope = assets.Where(a => a.SiteId == site && a.Status != AssetStatus.Disposed).ToList();
        return
        [
            new SyncDelta("assets", [.. inScope.Select(Row)], [.. assets.Except(inScope).Select(a => a.Id.Value)]),
            new SyncDelta(
                "meters",
                [.. meters.Where(m => m.InScope).Select(m => Row(m.Meter))],
                [.. meters.Where(m => !m.InScope).Select(m => m.Meter.Id.Value)]),
        ];
    }

    private static AssetSyncRow Row(Asset a) => new()
    {
        Id = a.Id.Value,
        Code = a.Code,
        Name = a.Name,
        Type = a.Type,
        SiteId = a.SiteId,
        Status = AssetRules.StatusCode(a.Status),
        Make = a.Make,
        Model = a.Model,
        SerialNumber = a.SerialNumber,
        Plate = a.Plate,
        LabelCode = AssetLabels.Text(a.LabelToken),
        FuelTankLitres = a.FuelTankLitres,
    };

    private static MeterSyncRow Row(Meter m) => new()
    {
        Id = m.Id.Value,
        AssetId = m.AssetId.Value,
        Kind = AssetRules.MeterKindCode(m.Kind),
        Unit = MeterRules.UnitCode(m.Kind),
        Status = MeterRules.StatusCode(m.Status),
        Office = new OfficeReadingRow(m.LastValue.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture), m.LastReadAt),
    };
}
