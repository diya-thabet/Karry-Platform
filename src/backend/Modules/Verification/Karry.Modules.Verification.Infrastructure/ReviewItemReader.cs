using Karry.Modules.Verification.Application;
using Karry.Modules.Verification.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Verification.Infrastructure;

/// <summary>Reads the review queue (ADR-0038 §1): the caller's sites, the filters asked for, by risk or by age, one page at a time.</summary>
internal sealed class ReviewItemReader(VerificationDbContext db) : IReviewItemReader
{
    public async Task<IReadOnlyList<ReviewItem>> SearchAsync(ReviewQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var statuses = query.Statuses.ToList();
        var items = OfRecord(AtSites(Flagged(query.Flag), query), query).Where(i => statuses.Contains(i.Status));
        items = Covered(items, query);
        if (query.OverdueOnly)
        {
            items = items.Where(i => i.EscalatedAt != null);
        }

        items = await AfterCursorAsync(items, query, cancellationToken).ConfigureAwait(false);
        var ordered = query.ByRisk ? items.OrderByDescending(i => i.Risk).ThenBy(i => i.Id) : items.OrderBy(i => i.Id);
        return await ordered.Take(query.Take).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A flag is an element of the jsonb array: no LINQ for it behind the value converter (RLS still applies).</summary>
    private IQueryable<ReviewItem> Flagged(string? flag) => flag is null
        ? db.Items.AsNoTracking()
        : db.Items.FromSql($"SELECT i.*, i.xmin FROM verification.review_items i WHERE jsonb_exists(i.flags, {flag})").AsNoTracking();

    /// <summary>The sites the caller may read, and the one asked for.</summary>
    private static IQueryable<ReviewItem> AtSites(IQueryable<ReviewItem> items, ReviewQuery query)
    {
        if (query.Sites is { } sites)
        {
            var allowed = sites.ToList();
            items = items.Where(i => allowed.Contains(i.SiteId));
        }

        return query.SiteId is { } site ? items.Where(i => i.SiteId == site) : items;
    }

    /// <summary>The record: its type, the asset it is about and who produced it.</summary>
    private static IQueryable<ReviewItem> OfRecord(IQueryable<ReviewItem> items, ReviewQuery query)
    {
        if (query.RecordType is { } type)
        {
            items = items.Where(i => i.RecordType == type);
        }

        if (query.AssetId is { } asset)
        {
            items = items.Where(i => i.AssetId == asset);
        }

        return query.ProducedBy is { } producer ? items.Where(i => i.ProducedBy == producer) : items;
    }

    /// <summary>The time the record covers starts in the range asked for.</summary>
    private static IQueryable<ReviewItem> Covered(IQueryable<ReviewItem> items, ReviewQuery query)
    {
        if (query.CoveredFrom is { } from)
        {
            items = items.Where(i => i.CoveredFrom >= from);
        }

        return query.CoveredBefore is { } before ? items.Where(i => i.CoveredFrom < before) : items;
    }

    /// <summary>By risk, the next page starts after the cursor item as it ranks now (an item escalated meanwhile moves up).</summary>
    private async Task<IQueryable<ReviewItem>> AfterCursorAsync(IQueryable<ReviewItem> items, ReviewQuery query, CancellationToken cancellationToken)
    {
        if (query.After is not { } after)
        {
            return items;
        }

        var cursor = new ReviewItemId(after);
        var risk = query.ByRisk
            ? await db.Items.AsNoTracking().Where(i => i.Id == cursor).Select(i => (int?)i.Risk).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            : null;
        return risk is { } rank ? items.Where(i => i.Risk < rank || (i.Risk == rank && i.Id > cursor)) : items.Where(i => i.Id > cursor);
    }
}
