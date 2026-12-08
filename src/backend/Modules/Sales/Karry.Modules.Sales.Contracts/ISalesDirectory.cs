namespace Karry.Modules.Sales.Contracts;

/// <summary>
/// A customer as the weighbridge sees it when it issues a ticket (ADR-0044 §2): <c>Blocked</c> gets no new ticket unless a
/// site manager overrides it (RULE-WB-07); <c>Basis</c> is how it is invoiced, "t" or "m3-loose".
/// </summary>
public sealed record CustomerSummary(Guid Id, string Code, bool Blocked, string Basis)
{
    /// <summary>The customer's legal name, as a ticket prints it.</summary>
    public string LegalName { get; init; } = string.Empty;

    /// <summary>The customer's tax number, for accounting exports; null when none is recorded.</summary>
    public string? TaxId { get; init; }
}

/// <summary>A product as the weighbridge sees it: the material fraction it sells (whose densities convert) and its sale unit.</summary>
public sealed record ProductSummary(Guid Id, string Name, Guid MaterialId, string SaleUnit);

/// <summary>
/// A sales order as the weighbridge sees it when a ticket names one (ADR-0051 §5): its parties, its unit (<c>t</c> or
/// <c>m3-loose</c>), whether it is cancelled, and its limit: the ordered quantity with the company's tolerance, past
/// which a ticket is flagged <c>ORDER_OVER_TOLERANCE</c> (exactly at it is not past it).
/// </summary>
public sealed record OrderSummary
{
    public required Guid Id { get; init; }

    public required Guid CustomerId { get; init; }

    public required Guid SiteId { get; init; }

    public required Guid ProductId { get; init; }

    public required string Unit { get; init; }

    public required decimal Limit { get; init; }

    public bool Cancelled { get; init; }
}

/// <summary>The company's customers and products, for other modules; read in the caller's unit of work (RLS).</summary>
public interface ISalesDirectory
{
    /// <summary>The customer, or null when there is none in this company.</summary>
    Task<CustomerSummary?> CustomerAsync(Guid customerId, CancellationToken cancellationToken);

    /// <summary>The product, or null when there is none in this company.</summary>
    Task<ProductSummary?> ProductAsync(Guid productId, CancellationToken cancellationToken);

    /// <summary>The sales order, or null when there is none in this company.</summary>
    Task<OrderSummary?> OrderAsync(Guid orderId, CancellationToken cancellationToken);
}
