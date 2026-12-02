using Karry.Modules.Materials.Application;
using Karry.Modules.Materials.Contracts;
using Karry.Modules.Materials.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Karry.Modules.Materials.Infrastructure;

internal sealed class MaterialStore(MaterialsDbContext db) : IMaterialStore
{
    public Task<Material?> FindAsync(MaterialId id, CancellationToken cancellationToken) =>
        db.Materials.SingleOrDefaultAsync(m => m.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Material>> ListAsync(bool includeArchived, CancellationToken cancellationToken) =>
        await db.Materials.AsNoTracking().Where(m => includeArchived || m.Status == MaterialStatus.Active).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<bool> TrySaveAsync(Material material, CancellationToken cancellationToken)
    {
        if (db.Entry(material).State == EntityState.Detached)
        {
            db.Materials.Add(material);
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

    public async Task<IReadOnlyList<Material>> FindByCodesAsync(IReadOnlyCollection<string> codes, CancellationToken cancellationToken) =>
        await db.Materials.Where(x => codes.Contains(x.Code)).ToListAsync(cancellationToken).ConfigureAwait(false);

    public void Add(Material material) => db.Materials.Add(material);

    public async Task<bool> TrySaveAllAsync(CancellationToken cancellationToken)
    {
        // One SaveChanges is one transaction: the materials, their outbox rows and ledger entries.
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

internal sealed class MaterialDirectory(MaterialsDbContext db) : IMaterialDirectory
{
    public Task<MaterialSummary?> FindAsync(Guid materialId, CancellationToken cancellationToken) =>
        db.Materials.AsNoTracking().Where(m => m.Id == new MaterialId(materialId))
            .Select(m => new MaterialSummary(m.Id.Value, m.Code, m.Name, m.Kind == MaterialKind.Product, m.Status == MaterialStatus.Archived))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<MaterialSummary>> ListAsync(CancellationToken cancellationToken) =>
        await db.Materials.AsNoTracking().OrderBy(m => m.Code)
            .Select(m => new MaterialSummary(m.Id.Value, m.Code, m.Name, m.Kind == MaterialKind.Product, m.Status == MaterialStatus.Archived))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
}

internal sealed class DensityBook(MaterialsDbContext db) : IDensityBook
{
    public async Task<LooseDensity?> LooseOnAsync(Guid materialId, DateOnly day, CancellationToken cancellationToken)
    {
        var material = await db.Materials.AsNoTracking().SingleOrDefaultAsync(m => m.Id == new MaterialId(materialId), cancellationToken).ConfigureAwait(false);
        if (material?.VersionOn(day) is not { } version)
        {
            return null;
        }

        return version.Loose is { } loose ? new LooseDensity(materialId, version.EffectiveFrom, loose, version.Moisture) : null;
    }
}
