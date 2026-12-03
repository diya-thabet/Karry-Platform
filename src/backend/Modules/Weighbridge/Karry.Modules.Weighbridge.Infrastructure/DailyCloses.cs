using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Karry.Modules.Weighbridge.Infrastructure;

/// <summary>
/// <c>daily_closes</c> (ADR-0051 §6): a site's day closed at most once, never changed or removed (a trigger in the
/// migration); the totals the weighmaster signed kept as they were.
/// </summary>
internal static class DailyCloseMapping
{
    private static readonly System.Text.Json.JsonSerializerOptions TotalsJson = new(System.Text.Json.JsonSerializerDefaults.Web);

    public static void Map(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DailyClose>(close =>
        {
            close.ToTable("daily_closes", t => t.HasCheckConstraint("ck_daily_closes_day", "from_at < to_at"));
            close.HasKey(c => c.Id);
            close.Property(c => c.Id).HasConversion(id => id.Value, value => new DailyCloseId(value)).ValueGeneratedNever();
            close.Property(c => c.From).HasColumnName("from_at");
            close.Property(c => c.To).HasColumnName("to_at");
            close.Property(c => c.Totals).HasColumnType("jsonb").HasConversion(
                totals => System.Text.Json.JsonSerializer.Serialize(totals, TotalsJson),
                json => System.Text.Json.JsonSerializer.Deserialize<DayTotals>(json, TotalsJson)!);
            close.Property(c => c.TotalsHash).HasMaxLength(80);
            close.Property(c => c.RecordHash).HasMaxLength(80);

            // ADR-0051 §6: a site's day is closed at most once; a later ticket finds its day by the instants.
            close.HasIndex(c => new { c.TenantId, c.SiteId, c.Day }).IsUnique();
            close.HasIndex(c => new { c.TenantId, c.SiteId, c.From });

            // One signed record, one close: an envelope never signs two.
            close.HasIndex(c => new { c.TenantId, c.EnvelopeId }).IsUnique();
            close.Ignore(c => c.DomainEvents);
            close.Ignore(c => c.AggregateKey);
        });
    }
}

internal sealed class DailyCloseStore(WeighbridgeDbContext db) : IDailyCloseStore
{
    public async Task<IReadOnlyList<DayTicket>> TicketsAsync(SiteDay day, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(day);
        var reversed = db.Reversals.Where(r => r.Status == ReversalStatus.Effective).Select(r => r.TicketId);
        return await db.Tickets.AsNoTracking()
            .Where(t => t.SiteId == day.SiteId && t.SecondPass.At >= day.From && t.SecondPass.At < day.To)
            .Select(t => new DayTicket
            {
                ProductId = t.Parties.ProductId,
                CustomerId = t.Parties.CustomerId,
                NetKg = (long)t.Amounts.NetKg,
                Reversed = reversed.Contains(t.Id),
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<DailyClose?> FindAsync(DailyCloseId id, CancellationToken cancellationToken) =>
        db.Closes.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, cancellationToken);

    public Task<DailyClose?> OfDayAsync(Guid siteId, DateOnly day, CancellationToken cancellationToken) =>
        db.Closes.AsNoTracking().SingleOrDefaultAsync(c => c.SiteId == siteId && c.Day == day, cancellationToken);

    public Task<bool> ClosedAtAsync(Guid siteId, DateTimeOffset instant, CancellationToken cancellationToken) =>
        db.Closes.AnyAsync(c => c.SiteId == siteId && c.From <= instant && instant < c.To, cancellationToken);

    public async Task<bool> TryAddAsync(DailyClose close, CancellationToken cancellationToken)
    {
        db.Closes.Add(close);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); // the close, its outbox and ledger rows
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}
