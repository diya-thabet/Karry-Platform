using Karry.Modules.Weighbridge.Contracts;
using Karry.Modules.Weighbridge.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Weighbridge.Infrastructure;

/// <summary>
/// Order progress from the tickets (ADR-0051 §5): the sum of the tickets naming an order, less those an effective
/// reversal cancels. One grouped query, in the caller's unit of work (RLS).
/// </summary>
internal sealed class OrderProgressReader(WeighbridgeDbContext db) : IOrderProgress
{
    public async Task<IReadOnlyDictionary<Guid, OrderDelivered>> DeliveredAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(orderIds);
        if (orderIds.Count == 0)
        {
            return new Dictionary<Guid, OrderDelivered>();
        }

        var reversed = db.Reversals.Where(r => r.Status == ReversalStatus.Effective).Select(r => r.TicketId);
        var rows = await db.Tickets.AsNoTracking()
            .Where(t => t.Parties.OrderId != null && orderIds.Contains(t.Parties.OrderId.Value) && !reversed.Contains(t.Id))
            .GroupBy(t => t.Parties.OrderId!.Value)
            .Select(g => new
            {
                OrderId = g.Key,
                Tickets = g.Count(),
                Tonnes = g.Sum(t => t.Amounts.Tonnes),
                CubicMetresLoose = g.Sum(t => t.Amounts.CubicMetresLoose ?? 0m),
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.ToDictionary(r => r.OrderId, r => new OrderDelivered(r.Tickets, r.Tonnes, r.CubicMetresLoose));
    }
}
