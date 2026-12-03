using System.Collections.Concurrent;
using Karry.Modules.Documents.Application;
using Karry.Modules.Documents.Domain;
using Karry.Modules.Documents.Infrastructure;
using Karry.Modules.Sales.Contracts;
using Karry.Modules.Weighbridge.Contracts;

namespace Karry.Modules.Documents.Tests;

/// <summary>What Weighbridge and Sales know of a ticket: the tickets by ID, the customers and products they name.</summary>
public sealed class TicketWorld : ITicketFacts, ISalesDirectory
{
    public static readonly Guid Customer = Guid.Parse("0192f0a1-0000-7000-8000-0000000000c1");

    public static readonly Guid Product = Guid.Parse("0192f0a1-0000-7000-8000-0000000000b1");

    public ConcurrentDictionary<Guid, TicketFacts> Tickets { get; } = new();

    public Task<TicketFacts?> FindAsync(Guid ticketId, CancellationToken cancellationToken) => Task.FromResult(Tickets.GetValueOrDefault(ticketId));

    public Task<CustomerSummary?> CustomerAsync(Guid customerId, CancellationToken cancellationToken) =>
        Task.FromResult<CustomerSummary?>(customerId == Customer ? new CustomerSummary(Customer, "CLI-1", false, "t") { LegalName = "Bâtisseurs du Cap" } : null);

    public Task<ProductSummary?> ProductAsync(Guid productId, CancellationToken cancellationToken) =>
        Task.FromResult<ProductSummary?>(productId == Product ? new ProductSummary(Product, "Gravier 8/16", Guid.CreateVersion7(), "t") : null);

    public Task<OrderSummary?> OrderAsync(Guid orderId, CancellationToken cancellationToken) => Task.FromResult<OrderSummary?>(null);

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
