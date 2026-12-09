using Karry.Modules.Fuel.Application;
using Karry.Modules.Fuel.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Karry.Modules.Fuel.Infrastructure;

internal sealed class OpeningStockStore(FuelDbContext db) : IOpeningStockStore
{
    public async Task<IReadOnlyList<OpeningStock>> ListAsync(StorageId storage, CancellationToken cancellationToken) =>
        await db.OpeningStocks.AsNoTracking().Where(o => o.StorageId == storage).OrderBy(o => o.Number)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<bool> TryAddAsync(OpeningStock opening, CancellationToken cancellationToken)
    {
        db.OpeningStocks.Add(opening);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}
