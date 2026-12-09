using Karry.Modules.Fuel.Application;
using Karry.Modules.Fuel.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Karry.Modules.Fuel.Infrastructure;

internal sealed class CalibrationStore(FuelDbContext db) : ICalibrationStore
{
    public async Task<IReadOnlyList<CalibrationVersion>> ListAsync(StorageId storage, CancellationToken cancellationToken) =>
        await db.Calibrations.AsNoTracking().Where(v => v.StorageId == storage).OrderBy(v => v.Number)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<bool> TryAddAsync(CalibrationVersion version, CancellationToken cancellationToken)
    {
        db.Calibrations.Add(version);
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
