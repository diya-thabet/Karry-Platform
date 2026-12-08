using Karry.Modules.Weighbridge.Contracts;
using Karry.Modules.Weighbridge.Domain;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>
/// Scale tickets for other modules (a ticket's PDF, its delivery note), with the truck's plate and the ticket's open
/// reversal; in the caller's unit of work (RLS).
/// </summary>
public sealed class TicketFactsReader(ITicketStore tickets, ITruckStore trucks, ITicketReversalStore reversals, SiteDays days) : ITicketFacts
{
    public async Task<TicketFacts?> FindAsync(Guid ticketId, CancellationToken cancellationToken)
    {
        if (await tickets.FindAsync(new ScaleTicketId(ticketId), cancellationToken).ConfigureAwait(false) is not { } ticket)
        {
            return null;
        }

        return await ReadAsync(ticket, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TicketFacts>> OfOrderDayAsync(OrderDay query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (await days.OfAsync(query.SiteId, query.Day, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return [];
        }

        var facts = new List<TicketFacts>();
        foreach (var ticket in await tickets.OfOrderAsync(query.OrderId, found.Day, cancellationToken).ConfigureAwait(false))
        {
            facts.Add(await ReadAsync(ticket, cancellationToken).ConfigureAwait(false));
        }

        return facts;
    }

    /// <summary>The ticket's facts with its truck's plate and open reversal.</summary>
    private async Task<TicketFacts> ReadAsync(ScaleTicket ticket, CancellationToken cancellationToken)
    {
        var truck = await trucks.FindAsync(new TruckId(ticket.Parties.TruckId), cancellationToken).ConfigureAwait(false);
        var reversal = await ReversalAsync(ticket.Id.Value, cancellationToken).ConfigureAwait(false);
        return Facts(ticket, truck?.Plate ?? string.Empty) with { Reversal = reversal };
    }

    /// <summary>The ticket's reversal pending or effective (one at most), as <c>pending</c> or <c>effective</c>; null when none.</summary>
    private async Task<string?> ReversalAsync(Guid ticketId, CancellationToken cancellationToken)
    {
        var all = await reversals.ListAsync(new ReversalQuery { TicketId = ticketId, Take = 50 }, cancellationToken).ConfigureAwait(false);
        return all.FirstOrDefault(r => r.Status != ReversalStatus.Declined)?.Status.ToString().ToLowerInvariant();
    }

    private static TicketFacts Facts(ScaleTicket ticket, string plate) => new()
    {
        Id = ticket.Id.Value,
        SiteId = ticket.SiteId,
        Number = ticket.Number,
        ProvisionalNumber = ticket.ProvisionalNumber,
        Direction = ticket.Direction == TicketDirection.Inbound ? "inbound" : "outbound",
        TruckPlate = plate,
        Driver = ticket.Parties.Driver,
        CustomerId = ticket.Parties.CustomerId,
        ProductId = ticket.Parties.ProductId,
        FirstPass = Pass(ticket.FirstPass),
        SecondPass = Pass(ticket.SecondPass),
        NetKg = ticket.Amounts.NetKg,
        Tonnes = ticket.Amounts.Tonnes,
        CubicMetresLoose = ticket.Amounts.CubicMetresLoose,
        Basis = ticket.Sale.Basis == TicketBasis.CubicMetresLoose ? "m3-loose" : "t",
        UnitPrice = ticket.Sale.Price.UnitPrice,
        Amount = ticket.Amounts.Amount,
        Currency = ticket.Sale.Price.Currency,
        Flags = ticket.Flags,
        Weighmaster = ticket.Weighmaster,
        EnvelopeId = ticket.EnvelopeId,
        IssuedAt = ticket.IssuedAt,
        CustomerSigned = ticket.Parties.CustomerSignature is not null,
    };

    private static TicketPassFacts Pass(Pass pass) => new(pass.Kg, pass.At, pass.Source == WeightSource.StoredTare ? "stored_tare" : "manual");
}
