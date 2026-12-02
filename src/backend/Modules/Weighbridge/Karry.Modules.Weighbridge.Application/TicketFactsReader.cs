using Karry.Modules.Weighbridge.Contracts;
using Karry.Modules.Weighbridge.Domain;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>Scale tickets for other modules (a ticket's PDF), with the truck's plate; in the caller's unit of work (RLS).</summary>
public sealed class TicketFactsReader(ITicketStore tickets, ITruckStore trucks) : ITicketFacts
{
    public async Task<TicketFacts?> FindAsync(Guid ticketId, CancellationToken cancellationToken)
    {
        if (await tickets.FindAsync(new ScaleTicketId(ticketId), cancellationToken).ConfigureAwait(false) is not { } ticket)
        {
            return null;
        }

        var truck = await trucks.FindAsync(new TruckId(ticket.Parties.TruckId), cancellationToken).ConfigureAwait(false);
        return Facts(ticket, truck?.Plate ?? string.Empty);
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
    };

    private static TicketPassFacts Pass(Pass pass) => new(pass.Kg, pass.At, pass.Source == WeightSource.StoredTare ? "stored_tare" : "manual");
}
