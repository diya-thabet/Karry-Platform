using Karry.Modules.Sales.Contracts;
using Karry.Modules.Weighbridge.Contracts;

namespace Karry.Modules.Documents.Tests;

/// <summary>Puts tickets, closes and orders into a <see cref="TicketWorld"/>.</summary>
public static class TicketRecords
{
    /// <summary>
    /// The close of 2026-12-02 at <paramref name="site"/>, signed at 18:00 UTC: two tickets (26 480 kg of gravel for the
    /// customer, 10 000 kg sold at the counter), one reversed apart, and <paramref name="after"/> tickets that came later.
    /// </summary>
    public static DayCloseFacts AddClose(this TicketWorld world, Guid site, int after = 0)
    {
        var close = new DayCloseFacts
        {
            Id = Guid.CreateVersion7(),
            SiteId = site,
            Day = new DateOnly(2026, 12, 2),
            ClosedAt = new DateTimeOffset(2026, 12, 2, 18, 0, 0, TimeSpan.Zero),
            Weighmaster = Guid.CreateVersion7(),
            Tickets = 2,
            Reversed = 1,
            NetKg = 36_480,
            Products = [new CloseLineFacts(TicketWorld.Product, 2, 36_480)],
            Customers = [new CloseLineFacts(null, 1, 10_000), new CloseLineFacts(TicketWorld.Customer, 1, 26_480)],
            TotalsHash = "sha256:" + new string('a', 64),
            AfterClose = after,
        };
        world.Closes[close.Id] = close;
        return close;
    }

    /// <summary>
    /// An order of the customer at <paramref name="site"/> with three loads on 2026-12-02: one delivered and signed by the
    /// customer, one whose reversal is effective, one whose reversal is asked for: 26.48 t, 20 t and 10 t.
    /// </summary>
    public static OrderSummary AddOrder(this TicketWorld world, Guid site)
    {
        var order = new OrderSummary { Id = Guid.CreateVersion7(), CustomerId = TicketWorld.Customer, SiteId = site, ProductId = TicketWorld.Product, Unit = "t", Limit = 100m };
        world.Orders[order.Id] = order;
        world.Loads[(order.Id, new DateOnly(2026, 12, 2))] =
        [
            world.Add(site, 4301) with { CustomerSigned = true },
            world.Add(site, 4302) with { Reversal = "effective", Tonnes = 20m },
            world.Add(site, 4303) with { Reversal = "pending", Tonnes = 10m },
        ];
        return order;
    }

    /// <summary>
    /// An outbound ticket of <paramref name="site"/>: 14 250 kg then 40 730 kg at 07:10 and 07:30 UTC on 2026-12-02,
    /// 26.48 t at 30 TND/t.
    /// </summary>
    public static TicketFacts Add(this TicketWorld world, Guid site, long? number, string? provisional = null)
    {
        var at = new DateTimeOffset(2026, 12, 2, 7, 10, 0, TimeSpan.Zero);
        var ticket = new TicketFacts
        {
            Id = Guid.CreateVersion7(),
            SiteId = site,
            Number = number,
            ProvisionalNumber = provisional,
            Direction = "outbound",
            TruckPlate = "123 TU 4567",
            Driver = "Karim",
            CustomerId = TicketWorld.Customer,
            ProductId = TicketWorld.Product,
            FirstPass = new TicketPassFacts(14_250m, at, "manual"),
            SecondPass = new TicketPassFacts(40_730m, at.AddMinutes(20), "manual"),
            NetKg = 26_480m,
            Tonnes = 26.48m,
            Basis = "t",
            UnitPrice = 30m,
            Amount = 794.4m,
            Currency = "TND",
            Flags = [],
            Weighmaster = Guid.CreateVersion7(),
            EnvelopeId = Guid.CreateVersion7(),
            IssuedAt = at.AddMinutes(21),
        };
        world.Tickets[ticket.Id] = ticket;
        return ticket;
    }
}
