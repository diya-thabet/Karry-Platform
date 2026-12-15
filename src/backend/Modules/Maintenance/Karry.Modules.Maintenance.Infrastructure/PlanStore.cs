using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Karry.Modules.Maintenance.Infrastructure;

internal sealed class PlanStore(MaintenanceDbContext db) : IPlanStore
{
    public Task<PreventivePlan?> FindAsync(PlanId id, CancellationToken cancellationToken) =>
        db.Plans.SingleOrDefaultAsync(p => p.Id == id, cancellationToken);

    public async Task<IReadOnlyList<PreventivePlan>> ListAsync(bool withArchived, CancellationToken cancellationToken) =>
        await db.Plans.AsNoTracking().Where(p => withArchived || !p.IsArchived).OrderByDescending(p => p.CreatedAt).Take(500)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<PlanBaseline>> BaselinesAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(taskIds);
        return await db.PlanBaselines.AsNoTracking().Where(b => taskIds.Contains(b.PlanTaskId)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveBaselinesAsync(IReadOnlyList<PlanBaseline> wanted, bool overwrite, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        var tasks = wanted.Select(w => w.PlanTaskId).Distinct().ToList();
        var have = await db.PlanBaselines.Where(b => tasks.Contains(b.PlanTaskId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var baseline in wanted)
        {
            if (have.Find(h => h.PlanTaskId == baseline.PlanTaskId && h.AssetId == baseline.AssetId) is { } existing)
            {
                if (overwrite)
                {
                    existing.MoveTo(baseline.Since);
                }
            }
            else
            {
                db.PlanBaselines.Add(baseline);
            }
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (!overwrite && ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Someone gave the same baseline at the same moment: the first one stands.
            db.ChangeTracker.Clear();
        }
    }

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
