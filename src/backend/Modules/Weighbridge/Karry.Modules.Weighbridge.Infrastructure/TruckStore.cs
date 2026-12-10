using System.Data.Common;
using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Karry.Modules.Weighbridge.Infrastructure;

internal sealed class TruckStore(WeighbridgeDbContext db) : ITruckStore
{
    public async Task<IReadOnlyList<Truck>> FindByKeysAsync(IReadOnlyCollection<string> plateKeys, CancellationToken cancellationToken) =>
        plateKeys.Count == 0 ? [] : await db.Trucks.Where(t => plateKeys.Contains(t.PlateKey)).ToListAsync(cancellationToken).ConfigureAwait(false);

    public void Add(Truck truck) => db.Trucks.Add(truck);

    /// <summary>One transaction with the outbox and ledger rows.</summary>
    public Task<bool> TrySaveAllAsync(CancellationToken cancellationToken) => db.TrySaveChangesAsync(cancellationToken);

    public Task<Truck?> FindAsync(TruckId id, CancellationToken cancellationToken) => db.Trucks.SingleOrDefaultAsync(t => t.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Truck>> SearchAsync(TruckSearch search, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);
        var query = db.Trucks.AsNoTracking();
        if (search.Status is { } wanted)
        {
            query = query.Where(t => t.Status == wanted);
        }

        if (search.HaulerId is { } hauler)
        {
            query = query.Where(t => t.HaulerId == hauler);
        }

        return await ByPlate(query, search.PlateKey).Take(search.Limit).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Trucks whose key holds the asked one, the exact plate first, then those starting with it; without one, all by plate.</summary>
    private static IQueryable<Truck> ByPlate(IQueryable<Truck> query, string? plateKey) =>
        string.IsNullOrEmpty(plateKey)
            ? query.OrderBy(t => t.PlateKey)
            // The key holds letters and digits only: nothing to escape in the pattern.
            : query.Where(t => t.PlateKey.Contains(plateKey))
                .OrderBy(t => t.PlateKey == plateKey ? 0 : t.PlateKey.StartsWith(plateKey) ? 1 : 2).ThenBy(t => t.PlateKey);

    public async Task<bool> TrySaveAsync(Truck truck, Func<DbConnection, DbTransaction, Task> alsoInTransaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(alsoInTransaction);
        db.AddIfNew(truck);

        // The truck, its outbox rows and ledger entries, and its review flag: one transaction.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await alsoInTransaction(db.Database.GetDbConnection(), transaction.GetDbTransaction()).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException ex) when (ex.IsSaveConflict())
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            db.ChangeTracker.Clear();
            return false;
        }
    }
}
