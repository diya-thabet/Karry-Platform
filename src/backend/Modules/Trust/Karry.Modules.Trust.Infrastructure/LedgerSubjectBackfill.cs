using Karry.BuildingBlocks.Outbox;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Trust.Application;
using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Trust.Infrastructure;

/// <summary>
/// One tenant at a time (row-level security applies), in batches, in sequence order (so a site inherited from an
/// earlier entry of the same entity is known). Entries of an event type this version does not know are left without a
/// subject.
/// </summary>
internal sealed class LedgerSubjectBackfill(IServiceScopeFactory scopes, EventSerializer events) : ILedgerSubjectBackfill
{
    private const int Batch = 500;

    public async Task<int> RunAsync(IEnumerable<TenantId> tenants, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenants);
        var added = 0;
        foreach (var tenant in tenants)
        {
            added += await RunAsync(tenant, cancellationToken).ConfigureAwait(false);
        }

        return added;
    }

    /// <summary>One tenant's entries without a subject row, in batches by sequence.</summary>
    private async Task<int> RunAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(tenant);
        var db = scope.ServiceProvider.GetRequiredService<TrustDbContext>();
        var run = new TenantRun(db, new Dictionary<(string Entity, string Id), Guid>(), tenant); // latest site per entity, this run
        var added = 0;
        for (long after = 0; ;)
        {
            var entries = await db.LedgerEntries.AsNoTracking()
                .Where(e => e.Seq > after && !db.LedgerSubjects.Any(s => s.Seq == e.Seq))
                .OrderBy(e => e.Seq).Take(Batch)
                .Select(e => new PendingEntry(e.Seq, e.EventType, e.Payload))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (entries.Count == 0)
            {
                return added;
            }

            added += await IndexAsync(run, entries, cancellationToken).ConfigureAwait(false);
            db.ChangeTracker.Clear();
            after = entries[^1].Seq;
        }
    }

    /// <summary>Saves the subjects of one batch; how many it added.</summary>
    private async Task<int> IndexAsync(TenantRun run, List<PendingEntry> entries, CancellationToken cancellationToken)
    {
        var added = 0;
        foreach (var entry in entries)
        {
            if (await SubjectRowAsync(run, entry, cancellationToken).ConfigureAwait(false) is { } row)
            {
                run.Db.LedgerSubjects.Add(row);
                added++;
            }
        }

        await run.Db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return added;
    }

    private sealed record PendingEntry(long Seq, string EventType, string Payload);

    /// <summary>One tenant's backfill: its database, the latest site found per entity so far, the tenant.</summary>
    private sealed record TenantRun(TrustDbContext Db, Dictionary<(string Entity, string Id), Guid> Sites, TenantId Tenant);

    /// <summary>The entry's subject, its site the event's own or its entity's latest; null for an event no module reads any more.</summary>
    private async Task<LedgerSubjectRow?> SubjectRowAsync(TenantRun run, PendingEntry entry, CancellationToken cancellationToken)
    {
        var (db, sites, tenant) = run;
        if (events.Deserialize(entry.EventType, entry.Payload) is not { } domainEvent)
        {
            return null;
        }

        var subject = AuditSubject.Of(domainEvent);
        var site = subject.SiteId ?? await LatestSiteAsync(db, sites, subject, cancellationToken).ConfigureAwait(false);
        if (site is { } known && subject.EntityId is { } entityId)
        {
            sites[(subject.Entity, entityId)] = known;
        }

        return new LedgerSubjectRow
        {
            TenantId = tenant,
            Seq = entry.Seq,
            Actor = subject.Actor,
            EntityType = subject.Entity,
            EntityId = subject.EntityId,
            SiteId = site,
        };
    }

    /// <summary>Like the ledger writer: an entry without a site takes its entity's latest known one.</summary>
    private static async Task<Guid?> LatestSiteAsync(TrustDbContext db, Dictionary<(string Entity, string Id), Guid> sites,
        AuditSubject subject, CancellationToken cancellationToken)
    {
        if (subject.EntityId is not { } entityId)
        {
            return null;
        }

        if (sites.TryGetValue((subject.Entity, entityId), out var known))
        {
            return known;
        }

        return await db.LedgerSubjects.AsNoTracking()
            .Where(s => s.EntityType == subject.Entity && s.EntityId == entityId && s.SiteId != null)
            .OrderByDescending(s => s.Seq).Select(s => s.SiteId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }
}
