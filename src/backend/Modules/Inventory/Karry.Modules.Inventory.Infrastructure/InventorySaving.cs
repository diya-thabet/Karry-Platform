using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Karry.Modules.Inventory.Infrastructure;

internal static class InventorySaving
{
    /// <summary>
    /// One transaction: the record, its outbox rows and ledger entries. False, with nothing saved, when a unique value is
    /// taken or the record changed meanwhile.
    /// </summary>
    public static async Task<bool> TrySaveAsync(this InventoryDbContext db, CancellationToken cancellationToken)
    {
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
