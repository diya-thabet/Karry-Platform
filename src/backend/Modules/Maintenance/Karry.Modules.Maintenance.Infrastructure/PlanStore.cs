using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Maintenance.Infrastructure;

internal sealed class PlanStore(MaintenanceDbContext db) : IPlanStore
{
    public Task<PreventivePlan?> FindAsync(PlanId id, CancellationToken cancellationToken) =>
        db.Plans.SingleOrDefaultAsync(p => p.Id == id, cancellationToken);

    public async Task<IReadOnlyList<PreventivePlan>> ListAsync(bool withArchived, CancellationToken cancellationToken) =>
        await db.Plans.AsNoTracking().Where(p => withArchived || !p.IsArchived).OrderByDescending(p => p.CreatedAt).Take(500)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<bool> TrySaveAsync(PreventivePlan plan, CancellationToken cancellationToken)
    {
        if (db.Entry(plan).State == EntityState.Detached)
        {
            db.Plans.Add(plan);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}
