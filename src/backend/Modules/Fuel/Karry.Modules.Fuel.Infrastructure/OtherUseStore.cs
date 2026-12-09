using Karry.BuildingBlocks.Sync;
using Karry.Modules.Fuel.Application;
using Karry.Modules.Fuel.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Karry.Modules.Fuel.Infrastructure;

internal sealed class OtherUseStore(FuelDbContext db) : IOtherUseStore
{
    public Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken) => db.JoinAsync(transaction, cancellationToken);

    public Task<FuelOtherUse?> FindAsync(OtherUseId id, CancellationToken cancellationToken) =>
        db.OtherUses.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, cancellationToken);

    public async Task<IReadOnlyList<FuelOtherUse>> ListAsync(StorageId storage, int take, CancellationToken cancellationToken) =>
        await db.OtherUses.AsNoTracking().Where(u => u.StorageId == storage).OrderByDescending(u => u.At).ThenBy(u => u.Id)
            .Take(take).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task AddAsync(FuelOtherUse use, CancellationToken cancellationToken)
    {
        db.OtherUses.Add(use);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OtherUseDecision>> DecisionsAsync(IReadOnlyCollection<OtherUseId> ids, CancellationToken cancellationToken) =>
        await db.OtherUseDecisions.AsNoTracking().Where(d => ids.Contains(d.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<bool> TryAddDecisionAsync(OtherUseDecision decision, CancellationToken cancellationToken)
    {
        db.OtherUseDecisions.Add(decision);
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
