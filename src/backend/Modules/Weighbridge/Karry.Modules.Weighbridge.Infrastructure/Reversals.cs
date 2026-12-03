using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;
using Microsoft.EntityFrameworkCore;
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
