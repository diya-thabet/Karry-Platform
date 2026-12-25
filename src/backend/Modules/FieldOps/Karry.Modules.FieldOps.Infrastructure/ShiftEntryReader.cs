using Karry.BuildingBlocks.Persistence;
using Karry.Modules.FieldOps.Application;
using Karry.Modules.FieldOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.FieldOps.Infrastructure;

internal sealed class ShiftEntryReader(FieldOpsDbContext db) : IShiftEntryReader
{
    private static readonly IReadOnlyList<string> NoFlags = [];

    public async Task<IReadOnlyList<ShiftEntryVersion>> SearchAsync(EntryQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return await db.ShiftEntries.AsNoTracking()
            .Where(e => !db.ShiftEntries.Any(later => later.RootId == e.RootId && later.Version > e.Version))
            .WhereGiven(query.Sites, sites => e => sites.Contains(e.SiteId))
            .WhereGiven(query.SiteId, site => e => e.SiteId == site)
            .WhereGiven(query.ShiftDate, date => e => e.ShiftDate == date)
            .WhereGiven(query.From, from => e => e.ShiftDate >= from)
            .WhereGiven(query.To, to => e => e.ShiftDate <= to)
            .WhereGiven(query.During, period => e => e.StartedAt < period.To && (e.EndedAt == null || e.EndedAt > period.From))
            .WhereGiven(query.ShiftCode, code => e => e.ShiftCode == code)
            .WhereGiven(query.AssetId, asset => e => e.AssetId == asset)
            .WhereGiven(query.OperatorId, person => e => e.OperatorId == person)
            .WhereGiven(query.Status, status => e => e.Status == status)
            .WhereGiven(query.Flagged, flagged => flagged ? e => e.Flags != NoFlags : e => e.Flags == NoFlags)
            .WhereGiven(query.Ids?.ToList(), ids => e => ids.Contains(e.RootId))
            .WhereGiven(query.After, after => e => e.RootId.CompareTo(after) < 0)
            .OrderByDescending(e => e.RootId).Take(query.Take).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ShiftEntryVersion>> VersionsAsync(Guid rootId, CancellationToken cancellationToken) =>
        await db.ShiftEntries.AsNoTracking().Where(e => e.RootId == rootId).OrderBy(e => e.Version).ToListAsync(cancellationToken).ConfigureAwait(false);

    // A correction changes values, never the start time: every version of an entry starts at the same instant.
    public async Task<Guid?> PreviousOnMeterAsync(Guid meterId, DateTimeOffset before, Guid rootId, CancellationToken cancellationToken) =>
        await db.ShiftEntries.AsNoTracking()
            .Where(e => e.MeterId == meterId && e.StartedAt < before && e.RootId != rootId)
            .OrderByDescending(e => e.StartedAt).ThenByDescending(e => e.RootId)
            .Select(e => (Guid?)e.RootId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
}
