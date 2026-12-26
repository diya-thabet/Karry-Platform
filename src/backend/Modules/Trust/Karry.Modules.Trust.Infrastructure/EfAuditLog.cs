using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Karry.Modules.Trust.Application;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Trust.Infrastructure;

internal sealed class EfAuditLog(TrustDbContext db) : IAuditLog
{
    public async Task<IReadOnlyList<AuditEntry>> SearchAsync(AuditQuery query, CancellationToken cancellationToken) =>
        await Entries(Filtered(query).OrderByDescending(r => r.Entry.Seq).Take(query.Take))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<AuditSummary> SummaryAsync(AuditQuery query, CancellationToken cancellationToken)
    {
        var rows = Filtered(query);
        var count = await rows.LongCountAsync(cancellationToken).ConfigureAwait(false);
        var newest = await rows.MaxAsync(r => (long?)r.Entry.Seq, cancellationToken).ConfigureAwait(false);
        return new AuditSummary(count, newest);
    }

    public async IAsyncEnumerable<AuditEntry> StreamAsync(AuditQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Streamed, not buffered: an export holds up to 100 000 entries.
        await foreach (var entry in Entries(Filtered(query).OrderByDescending(r => r.Entry.Seq)).AsAsyncEnumerable()
            .WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            yield return entry;
        }
    }

    public async Task<IReadOnlyList<string>> ActorsAsync(AuditQuery query, CancellationToken cancellationToken) =>
        await Filtered(query).Where(r => r.Subject != null && r.Subject.Actor != null).Select(r => r.Subject!.Actor!)
            .Distinct().OrderBy(a => a).Take(query.Take).ToListAsync(cancellationToken).ConfigureAwait(false);

    private static IQueryable<AuditEntry> Entries(IQueryable<Row> rows) =>
        rows.Select(r => new AuditEntry(
            r.Entry.Seq, r.Entry.EventId, r.Entry.EventType, r.Entry.OccurredAt,
            r.Subject == null ? null : r.Subject.Actor, r.Subject == null ? null : r.Subject.EntityType,
            r.Subject == null ? null : r.Subject.EntityId, r.Subject == null ? null : r.Subject.SiteId, r.Entry.Payload));

    private IQueryable<Row> Filtered(AuditQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        // Left join: an entry of an event type this version does not know has no subject; it shows only unfiltered
        // and to company-wide readers.
        var rows =
            from entry in db.LedgerEntries.AsNoTracking()
            join indexed in db.LedgerSubjects.AsNoTracking() on entry.Seq equals indexed.Seq into subjects
            from subject in subjects.DefaultIfEmpty()
            select new Row { Entry = entry, Subject = subject };

        rows = When(rows, query.Before, before => r => r.Entry.Seq < before);
        rows = When(rows, query.Sites, sites => r => r.Subject != null && r.Subject.SiteId != null && sites.Contains(r.Subject.SiteId.Value));
        rows = When(rows, query.SiteId, site => r => r.Subject != null && r.Subject.SiteId == site);
        rows = When(rows, query.Actor, actor => r => r.Subject != null && r.Subject.Actor == actor);
        rows = When(rows, query.EntityType, type => r => r.Subject != null && r.Subject.EntityType == type);
        rows = When(rows, query.EntityId, id => r => r.Subject != null && r.Subject.EntityId == id);
        rows = When(rows, query.EventType, type => r => r.Entry.EventType == type);
        rows = When(rows, query.From, from => r => r.Entry.OccurredAt >= from);
        return When(rows, query.To, to => r => r.Entry.OccurredAt <= to);
    }

    /// <summary>The rows a filter keeps; every row when it is not asked for (an empty list of sites is asked for, and keeps none).</summary>
    private static IQueryable<Row> When<T>(IQueryable<Row> rows, T? asked, Func<T, Expression<Func<Row, bool>>> filter)
        where T : class => asked is null ? rows : rows.Where(filter(asked));

    private static IQueryable<Row> When<T>(IQueryable<Row> rows, T? asked, Func<T, Expression<Func<Row, bool>>> filter)
        where T : struct => asked is { } value ? rows.Where(filter(value)) : rows;

    private sealed class Row
    {
        public required LedgerEntryRow Entry { get; init; }

        public LedgerSubjectRow? Subject { get; init; }
    }
}
