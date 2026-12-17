using Karry.Modules.Billing.Application;
using Karry.Modules.Billing.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Karry.Modules.Billing.Infrastructure;

/// <summary>The current tenant's upgrade requests (the query filter and RLS keep other tenants' rows out).</summary>
internal sealed class UpgradeRequestStore(BillingDbContext db) : IUpgradeRequestStore
{
    public async Task<IReadOnlyList<UpgradeRequest>> ListAsync(CancellationToken cancellationToken) =>
        await db.UpgradeRequests.OrderByDescending(r => r.RequestedAt).ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<UpgradeRequest?> FindAsync(UpgradeRequestId id, CancellationToken cancellationToken) =>
        db.UpgradeRequests.SingleOrDefaultAsync(r => r.Id == id, cancellationToken);

    public void Add(UpgradeRequest request) => db.UpgradeRequests.Add(request);

    public async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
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
