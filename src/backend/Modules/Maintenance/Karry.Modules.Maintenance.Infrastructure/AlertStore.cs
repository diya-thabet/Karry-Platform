using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Karry.Modules.Maintenance.Infrastructure;

internal sealed class AlertStore(MaintenanceDbContext db) : IAlertStore
{
    public Task<ProcurementAlert?> FindAsync(ProcurementAlertId id, CancellationToken cancellationToken) =>
        db.Alerts.SingleOrDefaultAsync(a => a.Id == id, cancellationToken);

    public Task<ProcurementAlert?> OfInstallationAsync(Guid installationId, CancellationToken cancellationToken) =>
        db.Alerts.SingleOrDefaultAsync(a => a.InstallationId == installationId, cancellationToken);

    public async Task<IReadOnlySet<Guid>> AlertedAsync(IReadOnlyCollection<Guid> installationIds, CancellationToken cancellationToken)
    {
        var wanted = installationIds.ToList();
        return await db.Alerts.Where(a => wanted.Contains(a.InstallationId)).Select(a => a.InstallationId).ToHashSetAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ProcurementAlert>> ListAsync(bool includeFinished, CancellationToken cancellationToken) =>
        await db.Alerts.AsNoTracking()
            .Where(a => includeFinished || (a.Status != AlertStatus.Closed && a.Status != AlertStatus.Dismissed))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<ProcurementAlert>> UnescalatedAsync(CancellationToken cancellationToken) =>
        await db.Alerts
            .Where(a => a.EscalatedAt == null && (a.Status == AlertStatus.Open || a.Status == AlertStatus.Acknowledged))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<bool> TrySaveAsync(ProcurementAlert alert, CancellationToken cancellationToken)
    {
        if (db.Entry(alert).State == EntityState.Detached)
        {
            db.Alerts.Add(alert);
        }

        return SaveAsync(cancellationToken);
    }

    public Task<MaintenanceSettings?> SettingsAsync(CancellationToken cancellationToken) => db.Settings.SingleOrDefaultAsync(cancellationToken);

    public Task<bool> TrySaveAsync(MaintenanceSettings settings, CancellationToken cancellationToken)
    {
        if (db.Entry(settings).State == EntityState.Detached)
        {
            db.Settings.Add(settings);
        }

        return SaveAsync(cancellationToken);
    }

    private async Task<bool> SaveAsync(CancellationToken cancellationToken)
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
