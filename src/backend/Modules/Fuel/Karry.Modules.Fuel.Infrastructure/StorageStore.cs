using Karry.Modules.Fuel.Application;
using Karry.Modules.Fuel.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Karry.Modules.Fuel.Infrastructure;

internal sealed class StorageStore(FuelDbContext db) : IStorageStore
{
    public Task<FuelStorage?> FindAsync(StorageId id, CancellationToken cancellationToken) =>
        db.Storages.SingleOrDefaultAsync(s => s.Id == id, cancellationToken);

    public async Task<IReadOnlyList<FuelStorage>> ListAsync(StorageFilter filter, CancellationToken cancellationToken)
    {
        var storages = db.Storages.AsNoTracking();
        if (filter.SiteId is { } site)
        {
            storages = storages.Where(s => s.SiteId == site);
        }

        if (filter.VisibleSites is { } visible)
        {
            storages = storages.Where(s => visible.Contains(s.SiteId));
        }

        if (!filter.IncludeArchived)
        {
            storages = storages.Where(s => s.Status == StorageStatus.Active);
        }

        return await storages.OrderBy(s => s.Code).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> TrySaveAsync(FuelStorage storage, CancellationToken cancellationToken)
    {
        if (db.Entry(storage).State == EntityState.Detached)
        {
            db.Storages.Add(storage);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}
