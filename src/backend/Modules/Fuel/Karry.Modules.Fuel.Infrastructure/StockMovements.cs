using Karry.Modules.Fuel.Application;
using Karry.Modules.Fuel.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Fuel.Infrastructure;

internal sealed class StockMovements(FuelDbContext db) : IStockMovements
{
    public async Task<StockPoint?> LatestDipBeforeAsync(StorageId storage, DateTimeOffset before, CancellationToken cancellationToken)
    {
        var dip = await db.Dips.AsNoTracking()
            .Where(d => d.StorageId == storage && d.At < before && d.Litres != null)
            .OrderByDescending(d => d.At).ThenBy(d => d.Id)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return dip is { Litres: { } litres } ? new StockPoint { At = dip.At, DipCm = dip.DipMm / 10m, Litres = litres, Source = "dip" } : null;
    }

    public async Task<DateTimeOffset?> FirstDipFromAsync(StorageId storage, DateTimeOffset from, CancellationToken cancellationToken) =>
        await db.Dips.AsNoTracking()
            .Where(d => d.StorageId == storage && d.At >= from && d.Litres != null)
            .OrderBy(d => d.At)
            .Select(d => (DateTimeOffset?)d.At)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public async Task<MovementTotals> TotalsAsync(StorageId storage, DateTimeOffset after, DateTimeOffset until, CancellationToken cancellationToken)
    {
        var delivered = await db.Deliveries.AsNoTracking().Where(d => d.StorageId == storage && d.At > after && d.At <= until)
            .SumAsync(d => (decimal?)d.DeliveredLitres, cancellationToken).ConfigureAwait(false);
        return new MovementTotals(delivered ?? 0m, await RefuelledAsync(storage, after, until, cancellationToken).ConfigureAwait(false),
            await OtherUsesAsync(storage, after, until, cancellationToken).ConfigureAwait(false));
    }

    private async Task<decimal> RefuelledAsync(StorageId storage, DateTimeOffset after, DateTimeOffset until, CancellationToken cancellationToken) =>
        await db.Dispenses.AsNoTracking().Where(d => d.StorageId == storage && d.At > after && d.At <= until)
            .SumAsync(d => (decimal?)d.Litres, cancellationToken).ConfigureAwait(false) ?? 0m;

    private async Task<decimal> OtherUsesAsync(StorageId storage, DateTimeOffset after, DateTimeOffset until, CancellationToken cancellationToken) =>
        await db.OtherUses.AsNoTracking().Where(d => d.StorageId == storage && d.At > after && d.At <= until)
            .SumAsync(d => (decimal?)d.Litres, cancellationToken).ConfigureAwait(false) ?? 0m;
}
