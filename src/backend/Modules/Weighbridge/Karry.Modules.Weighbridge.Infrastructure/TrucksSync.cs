using Karry.BuildingBlocks.Sync;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Weighbridge.Infrastructure;

/// <summary>
/// A truck as the weighbridge desk keeps it (<c>@karry/offline</c> <c>TruckRow</c>): the plate and its search key, the
/// registered tare (kg, and the day it was established) and the legal payload (kg). Masses in kg.
/// </summary>
public sealed record TruckSyncRow(Guid Id, string Plate, string PlateKey, string Status)
{
    public decimal? TareKg { get; init; }

    public DateOnly? TareOn { get; init; }

    public decimal? MaxPayloadKg { get; init; }
}

/// <summary>
/// The company's usable trucks, for a weighbridge desk only (P3.5, ADR-0045 §4): a truck drives to any site, so the
/// collection is the company's; an archived one is sent as a remove. A field tablet gets nothing.
/// </summary>
internal sealed class TrucksSync(WeighbridgeDbContext db) : ISyncSource
{
    public async Task<IReadOnlyList<SyncDelta>> ChangesAsync(SyncScope scope, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Role != DeviceRoles.Weighbridge)
        {
            return [];
        }

        var trucks = await db.Trucks.AsNoTracking()
            .Where(t => since == null ? t.Status != TruckStatus.Archived : t.ChangedAt >= since)
            .OrderBy(t => t.PlateKey)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            new SyncDelta(
                "trucks",
                [.. trucks.Where(t => t.Status != TruckStatus.Archived).Select(Row)],
                [.. trucks.Where(t => t.Status == TruckStatus.Archived).Select(t => t.Id.Value)]),
        ];
    }

    private static TruckSyncRow Row(Truck truck) =>
        new(truck.Id.Value, truck.Plate, truck.PlateKey, truck.Status == TruckStatus.Unverified ? "unverified" : "active")
        {
            TareKg = truck.TareKg,
            TareOn = truck.TareOn,
            MaxPayloadKg = truck.MaxPayloadKg,
        };
}
