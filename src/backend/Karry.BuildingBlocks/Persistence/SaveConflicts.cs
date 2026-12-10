using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Karry.BuildingBlocks.Persistence;

/// <summary>
/// A save lost to someone else's: the row changed since it was loaded, or a unique value was taken in between. Stores
/// answer false for it, and their service says which.
/// </summary>
public static class SaveConflicts
{
    public static bool IsSaveConflict(this DbUpdateException exception) =>
        exception is DbUpdateConcurrencyException || exception?.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    /// <summary>Saves everything tracked (with its events, in one transaction); false on a conflict, with nothing left tracked.</summary>
    public static async Task<bool> TrySaveChangesAsync(this DbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException ex) when (ex.IsSaveConflict())
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>Tracks a record that is not tracked yet as a new one.</summary>
    public static void AddIfNew(this DbContext db, object record)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(record);
        if (db.Entry(record).State == EntityState.Detached)
        {
            db.Add(record);
        }
    }
}
