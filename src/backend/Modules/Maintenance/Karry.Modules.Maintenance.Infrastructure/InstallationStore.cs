using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Karry.Modules.Maintenance.Infrastructure;

internal sealed class InstallationStore(MaintenanceDbContext db) : IInstallationStore
{
    public Task<Installation?> FindAsync(InstallationId id, CancellationToken cancellationToken) =>
        db.Installations.SingleOrDefaultAsync(i => i.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Installation>> OfAssetAsync(Guid assetId, CancellationToken cancellationToken) =>
        await db.Installations.AsNoTracking().Where(i => i.AssetId == assetId).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<Installation>> FittedAsync(Guid? assetId, CancellationToken cancellationToken) =>
        await db.Installations.AsNoTracking()
            .Where(i => i.RemovedAt == null && (assetId == null || i.AssetId == assetId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public void Stage(Installation installation)
    {
        if (db.Entry(installation).State == EntityState.Detached)
        {
            db.Installations.Add(installation);
        }
    }

    public async Task<bool> TrySaveAsync(Installation installation, CancellationToken cancellationToken)
    {
        Stage(installation);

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
