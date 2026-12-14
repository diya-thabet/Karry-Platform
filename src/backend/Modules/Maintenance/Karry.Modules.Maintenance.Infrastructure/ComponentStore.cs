using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Karry.Modules.Maintenance.Infrastructure;

internal sealed class ComponentStore(MaintenanceDbContext db) : IComponentStore
{
    public Task<ComponentType?> FindAsync(ComponentTypeId id, CancellationToken cancellationToken) =>
        db.ComponentTypes.SingleOrDefaultAsync(p => p.Id == id, cancellationToken);

    public async Task<IReadOnlyList<ComponentType>> ListAsync(bool includeArchived, CancellationToken cancellationToken) =>
        await db.ComponentTypes.AsNoTracking().Where(p => includeArchived || p.Status == ComponentStatus.Active).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<bool> TrySaveAsync(ComponentType part, CancellationToken cancellationToken)
    {
        if (db.Entry(part).State == EntityState.Detached)
        {
            db.ComponentTypes.Add(part);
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
