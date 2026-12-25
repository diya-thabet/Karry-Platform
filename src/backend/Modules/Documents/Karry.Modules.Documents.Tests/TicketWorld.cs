using System.Collections.Concurrent;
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
}
