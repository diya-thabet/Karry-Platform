using Karry.Modules.Integrity.Application;
using Karry.Modules.Integrity.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Integrity.Infrastructure;

internal sealed class CaseStore(IntegrityDbContext db) : ICaseStore
{
    public async Task<IReadOnlyList<IntegrityCase>> ListAsync(CaseQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var cases = db.Cases.AsNoTracking();
        if (query.Sites is { } sites)
        {
            cases = cases.Where(c => c.SiteId != null && sites.Contains(c.SiteId.Value));
        }

        if (query.Open is { } open)
        {
            cases = open ? cases.Where(c => c.ResolvedAt == null) : cases.Where(c => c.ResolvedAt != null);
        }

        return await cases.OrderByDescending(c => c.OpenedAt).Take(query.Take).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<IntegrityCase?> FindAsync(IntegrityCaseId id, CancellationToken cancellationToken) =>
        db.Cases.SingleOrDefaultAsync(c => c.Id == id, cancellationToken);

    public async Task<IReadOnlyList<IntegrityFlag>> FlagsAsync(IReadOnlyCollection<IntegrityFlagId> ids, CancellationToken cancellationToken) =>
        await db.Flags.Where(f => ids.Contains(f.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<IntegrityFlag>> FlagsOfAsync(IntegrityCaseId id, CancellationToken cancellationToken) =>
        await db.Flags.Where(f => f.CaseId == id).OrderBy(f => f.OpenedAt).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<CaseComment>> CommentsAsync(IntegrityCaseId id, CancellationToken cancellationToken) =>
        await db.CaseComments.AsNoTracking().Where(c => c.CaseId == id).OrderBy(c => c.At).ToListAsync(cancellationToken).ConfigureAwait(false);

    public void Add(IntegrityCase opened) => db.Cases.Add(opened);

    public void Add(CaseComment comment) => db.CaseComments.Add(comment);

    public Task<bool> TrySaveAsync(CancellationToken cancellationToken) => SavedOrConflict.TrySaveAsync(db, cancellationToken);
}
