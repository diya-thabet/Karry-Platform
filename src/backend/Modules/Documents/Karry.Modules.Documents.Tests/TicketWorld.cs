using System.Collections.Concurrent;
using Karry.Modules.Documents.Application;
using Karry.Modules.Documents.Domain;
using Karry.Modules.Documents.Infrastructure;
using Karry.Modules.Sales.Contracts;
using Karry.Modules.Weighbridge.Contracts;

namespace Karry.Modules.Documents.Tests;

/// <summary>What Weighbridge and Sales know of a ticket: the tickets by ID, the customers and products they name.</summary>
public sealed class TicketWorld : ITicketFacts, ISalesDirectory, IDayCloseFacts
{
    public static readonly Guid Customer = Guid.Parse("0192f0a1-0000-7000-8000-0000000000c1");

    public static readonly Guid Product = Guid.Parse("0192f0a1-0000-7000-8000-0000000000b1");

    public ConcurrentDictionary<Guid, TicketFacts> Tickets { get; } = new();

    public ConcurrentDictionary<Guid, DayCloseFacts> Closes { get; } = new();

    public Task<TicketFacts?> FindAsync(Guid ticketId, CancellationToken cancellationToken) => Task.FromResult(Tickets.GetValueOrDefault(ticketId));

    Task<DayCloseFacts?> IDayCloseFacts.FindAsync(Guid closeId, CancellationToken cancellationToken) => Task.FromResult(Closes.GetValueOrDefault(closeId));

    /// <summary>
    /// The close of 2026-12-02 at <paramref name="site"/>, signed at 18:00 UTC: two tickets (26 480 kg of gravel for the
    /// customer, 10 000 kg sold at the counter), one reversed apart, and <paramref name="after"/> tickets that came later.
    /// </summary>
    public DayCloseFacts AddClose(Guid site, int after = 0)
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
            Products = [new CloseLineFacts(Product, 2, 36_480)],
            Customers = [new CloseLineFacts(null, 1, 10_000), new CloseLineFacts(Customer, 1, 26_480)],
            TotalsHash = "sha256:" + new string('a', 64),
            AfterClose = after,
        };
        Closes[close.Id] = close;
        return close;
    }

    public Task<CustomerSummary?> CustomerAsync(Guid customerId, CancellationToken cancellationToken) =>
        Task.FromResult<CustomerSummary?>(customerId == Customer ? new CustomerSummary(Customer, "CLI-1", false, "t") { LegalName = "Bâtisseurs du Cap" } : null);

    public Task<ProductSummary?> ProductAsync(Guid productId, CancellationToken cancellationToken) =>
        Task.FromResult<ProductSummary?>(productId == Product ? new ProductSummary(Product, "Gravier 8/16", Guid.CreateVersion7(), "t") : null);

    public ConcurrentDictionary<Guid, OrderSummary> Orders { get; } = new();

    /// <summary>The loads of each order's day, as Weighbridge would read them.</summary>
    public ConcurrentDictionary<(Guid Order, DateOnly Day), IReadOnlyList<TicketFacts>> Loads { get; } = new();

    public Task<OrderSummary?> OrderAsync(Guid orderId, CancellationToken cancellationToken) => Task.FromResult(Orders.GetValueOrDefault(orderId));

    public Task<IReadOnlyList<TicketFacts>> OfOrderDayAsync(OrderDay query, CancellationToken cancellationToken) =>
        Task.FromResult(Loads.GetValueOrDefault((query.OrderId, query.Day)) ?? []);

    /// <summary>
    /// An order of the customer at <paramref name="site"/> with three loads on 2026-12-02: one delivered and signed by the
    /// customer, one whose reversal is effective, one whose reversal is asked for: 26.48 t, 20 t and 10 t.
    /// </summary>
    public OrderSummary AddOrder(Guid site)
    {
        var order = new OrderSummary { Id = Guid.CreateVersion7(), CustomerId = Customer, SiteId = site, ProductId = Product, Unit = "t", Limit = 100m };
        Orders[order.Id] = order;
        Loads[(order.Id, new DateOnly(2026, 12, 2))] =
        [
            Add(site, 4301) with { CustomerSigned = true },
            Add(site, 4302) with { Reversal = "effective", Tonnes = 20m },
            Add(site, 4303) with { Reversal = "pending", Tonnes = 10m },
        ];
        return order;
    }

    /// <summary>
    /// An outbound ticket of <paramref name="site"/>: 14 250 kg then 40 730 kg at 07:10 and 07:30 UTC on 2026-12-02,
    /// 26.48 t at 30 TND/t.
    /// </summary>
    public TicketFacts Add(Guid site, long? number, string? provisional = null)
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
            CustomerId = Customer,
            ProductId = Product,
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
        Tickets[ticket.Id] = ticket;
        return ticket;
    }
}

/// <summary>The real ticket renderer, keeping the verification address of each PDF (the token is only in its QR).</summary>
public sealed class TicketRenderer : IScaleTicketRenderer
{
    public ConcurrentQueue<Uri> Addresses { get; } = new();

    public byte[] Render(ScaleTicketContent content, Uri verification, TicketPrint print)
    {
        Addresses.Enqueue(verification);
        return ScaleTicketPdf.Render(content, verification, print);
    }
}
