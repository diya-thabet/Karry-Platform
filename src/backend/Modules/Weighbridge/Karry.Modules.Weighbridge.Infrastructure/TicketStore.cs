using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Weighbridge.Infrastructure;

internal sealed class TicketStore(WeighbridgeDbContext db) : ITicketStore
{
    public Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken) => db.JoinAsync(transaction, cancellationToken);

    public Task<ScaleTicket?> FindAsync(ScaleTicketId id, CancellationToken cancellationToken) =>
        db.Tickets.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, cancellationToken);

    public async Task<IReadOnlyList<ScaleTicket>> OfOrderAsync(Guid orderId, SiteDay day, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(day);
        return await db.Tickets.AsNoTracking()
            .Where(t => t.Parties.OrderId == orderId && t.SiteId == day.SiteId && t.SecondPass.At >= day.From && t.SecondPass.At < day.To)
            .OrderBy(t => t.SecondPass.At)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ScaleTicket>> OfPeriodAsync(Guid siteId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
        await db.Tickets.AsNoTracking()
            .Where(t => t.SiteId == siteId && t.SecondPass.At >= from && t.SecondPass.At < to)
            .OrderBy(t => t.SecondPass.At).ThenBy(t => t.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public async Task<IReadOnlyList<ScaleTicket>> DeparturesAsync(Guid truckId, DateTimeOffset at, TimeSpan within, CancellationToken cancellationToken)
    {
        var (from, to) = (at - within, at + within);
        return await db.Tickets.AsNoTracking()
            .Where(t => t.Parties.TruckId == truckId && t.Direction == TicketDirection.Outbound && t.SecondPass.At >= from && t.SecondPass.At <= to)
            .Where(t => !db.Reversals.Any(r => r.TicketId == t.Id && r.Status == ReversalStatus.Effective))
            .OrderBy(t => t.SecondPass.At).ThenBy(t => t.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ScaleTicket>> SearchAsync(TicketQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var tickets = db.Tickets.AsNoTracking();
        if (query.SiteId is { } site)
        {
            tickets = tickets.Where(t => t.SiteId == site);
        }

        if (query.CustomerId is { } customer)
        {
            tickets = tickets.Where(t => t.Parties.CustomerId == customer);
        }

        if (query.ProductId is { } product)
        {
            tickets = tickets.Where(t => t.Parties.ProductId == product);
        }

        tickets = Issued(tickets, query.From, query.To);
        return await tickets.OrderByDescending(t => t.IssuedAt).Take(query.Take).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private static IQueryable<ScaleTicket> Issued(IQueryable<ScaleTicket> tickets, DateTimeOffset? from, DateTimeOffset? to)
    {
        if (from is { } start)
        {
            tickets = tickets.Where(t => t.IssuedAt >= start);
        }

        return to is { } end ? tickets.Where(t => t.IssuedAt < end) : tickets;
    }

    public Task<bool> CorrectedAsync(Guid reversalId, CancellationToken cancellationToken) =>
        db.Tickets.AnyAsync(t => t.Corrects != null && t.Corrects.ReversalId == reversalId, cancellationToken);

    public Task<NumberBlock?> BlockOfAsync(Guid deviceId, long number, CancellationToken cancellationToken) =>
        db.Blocks.SingleOrDefaultAsync(b => b.DeviceId == deviceId && b.Status == NumberBlockStatus.Open && b.First <= number && b.Last >= number, cancellationToken);

    /// <summary>The ticket, the consumed block, outbox and ledger rows: one transaction.</summary>
    public Task<bool> TryAddAsync(ScaleTicket ticket, CancellationToken cancellationToken)
    {
        db.Tickets.Add(ticket);
        return db.TrySaveChangesAsync(cancellationToken);
    }
}
