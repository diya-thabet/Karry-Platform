using System.Data.Common;
using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Karry.Modules.Weighbridge.Infrastructure;

/// <summary>
/// <c>ticket_reversals</c> (ADR-0051): what the desk signed never changes, the decision is added once (a trigger keeps
/// both); a ticket has at most one reversal pending or effective.
/// </summary>
internal static class ReversalMapping
{
    public static void Map(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TicketReversal>(reversal =>
        {
            reversal.ToTable("ticket_reversals", t =>
                t.HasCheckConstraint("ck_ticket_reversals_decided", "(status = 'Pending') = (decided_at IS NULL)"));
            reversal.HasKey(r => r.Id);
            reversal.Property(r => r.Id).HasConversion(id => id.Value, value => new TicketReversalId(value)).ValueGeneratedNever();
            reversal.Property(r => r.TicketId).HasConversion(id => id.Value, value => new ScaleTicketId(value));
            reversal.Property(r => r.Reason).HasMaxLength(ReversalRules.ReasonMaxLength);
            reversal.Property(r => r.RecordHash).HasMaxLength(80);
            reversal.Property(r => r.Status).HasConversion<string>().HasMaxLength(12);
            reversal.Property(r => r.DecidedBy).HasMaxLength(200);
            reversal.Property(r => r.DeclineReason).HasMaxLength(ReversalRules.ReasonMaxLength);
            reversal.Property(r => r.Version).IsRecordVersion();

            // One open reversal per ticket (ADR-0051 §1): a declined one leaves the ticket reversible again.
            reversal.HasIndex(r => new { r.TenantId, r.TicketId }).IsUnique().HasFilter("status <> 'Declined'");
            reversal.HasIndex(r => new { r.TenantId, r.SiteId, r.RequestedAt });

            // One signed record, one reversal: an envelope never signs two.
            reversal.HasIndex(r => new { r.TenantId, r.EnvelopeId }).IsUnique();
            reversal.Ignore(r => r.DomainEvents);
            reversal.Ignore(r => r.AggregateKey);
        });
    }
}

internal sealed class ReversalStore(WeighbridgeDbContext db) : ITicketReversalStore
{
    public Task<TicketReversal?> FindAsync(TicketReversalId id, CancellationToken cancellationToken) =>
        db.Reversals.SingleOrDefaultAsync(r => r.Id == id, cancellationToken);

    public Task<bool> OpenOfAsync(ScaleTicketId ticket, CancellationToken cancellationToken) =>
        db.Reversals.AnyAsync(r => r.TicketId == ticket && r.Status != ReversalStatus.Declined, cancellationToken);

    public async Task<IReadOnlyList<TicketReversal>> ListAsync(ReversalQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reversals = db.Reversals.AsNoTracking();
        if (query.SiteId is { } site)
        {
            reversals = reversals.Where(r => r.SiteId == site);
        }

        if (query.TicketId is { } ticket)
        {
            reversals = reversals.Where(r => r.TicketId == new ScaleTicketId(ticket));
        }

        if (query.Status is { } status)
        {
            reversals = reversals.Where(r => r.Status == status);
        }

        return await reversals.OrderByDescending(r => r.RequestedAt).Take(query.Take).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> TryAddAsync(TicketReversal reversal, CancellationToken cancellationToken)
    {
        db.Reversals.Add(reversal);
        return TrySaveAsync(cancellationToken);
    }

    public async Task<bool> TrySaveAsync(Func<DbConnection, DbTransaction, Task> alsoInTransaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(alsoInTransaction);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (!await TrySaveAsync(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        await alsoInTransaction(db.Database.GetDbConnection(), transaction.GetDbTransaction()).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlySet<ScaleTicketId>> EffectiveAmongAsync(IReadOnlyCollection<ScaleTicketId> tickets, CancellationToken cancellationToken)
    {
        var found = await db.Reversals.AsNoTracking()
            .Where(r => r.Status == ReversalStatus.Effective && tickets.Contains(r.TicketId))
            .Select(r => r.TicketId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return found.ToHashSet();
    }

    public async Task<IReadOnlyList<WeighmasterReversals>> RatesAsync(Guid siteId, DateTimeOffset since, CancellationToken cancellationToken)
    {
        var rows = await db.Tickets.AsNoTracking()
            .Where(t => t.SiteId == siteId && t.SecondPass.At >= since)
            .Select(t => new { t.Weighmaster, Reversed = db.Reversals.Any(r => r.TicketId == t.Id && r.Status == ReversalStatus.Effective) })
            .GroupBy(t => t.Weighmaster)
            .Select(g => new { Weighmaster = g.Key, Tickets = g.Count(), Reversed = g.Sum(t => t.Reversed ? 1 : 0) })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. rows.Select(r => new WeighmasterReversals(r.Weighmaster, r.Tickets, r.Reversed))];
    }

    public async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); // the reversal, its outbox and ledger rows
            return true;
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}

/// <summary>The tickets reversed in the period, for the integrity dashboard (US-P3-INT-01 AC1).</summary>
internal sealed class ReversalCount(WeighbridgeDbContext db) : IDashboardCounts
{
    public async Task<DashboardCount> CountAsync(DashboardScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var reversals = db.Reversals.AsNoTracking().Where(r => r.Status == ReversalStatus.Effective && r.RequestedAt >= scope.Since);
        if (scope.Sites is { } sites)
        {
            reversals = reversals.Where(r => sites.Contains(r.SiteId));
        }

        return new DashboardCount(DashboardTiles.Reversals, await reversals.CountAsync(cancellationToken).ConfigureAwait(false));
    }
}

/// <summary>The weighmasters by the share of their tickets reversed in the period (US-P3-INT-01 AC2).</summary>
internal sealed class WeighmasterBoard(WeighbridgeDbContext db, IUserNames names) : ILeaderboards
{
    public async Task<Leaderboard> RankAsync(DashboardScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var tickets = db.Tickets.AsNoTracking().Where(t => t.SecondPass.At >= scope.Since);
        if (scope.Sites is { } sites)
        {
            tickets = tickets.Where(t => sites.Contains(t.SiteId));
        }

        var rows = await tickets
            .Select(t => new { t.Weighmaster, Reversed = db.Reversals.Any(r => r.TicketId == t.Id && r.Status == ReversalStatus.Effective) })
            .GroupBy(t => t.Weighmaster)
            .Select(g => new { Weighmaster = g.Key, Tickets = g.Count(), Reversed = g.Sum(t => t.Reversed ? 1 : 0) })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var known = await names.ByIdAsync([.. rows.Select(r => r.Weighmaster)], cancellationToken).ConfigureAwait(false);
        return Leaderboard.Of(
            Leaderboard.Weighmasters, rows.Select(r => new LeaderRow(r.Weighmaster.ToString("D"), known.GetValueOrDefault(r.Weighmaster), r.Tickets, r.Reversed)));
    }
}
