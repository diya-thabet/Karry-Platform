namespace Karry.Modules.Sales.Contracts;

/// <summary>
/// A customer as the weighbridge sees it when it issues a ticket (ADR-0044 §2): <c>Blocked</c> gets no new ticket unless a
/// site manager overrides it (RULE-WB-07); <c>Basis</c> is how it is invoiced, "t" or "m3-loose".
/// </summary>
public sealed record CustomerSummary(Guid Id, string Code, bool Blocked, string Basis)
{
    /// <summary>The customer's legal name, as a ticket prints it.</summary>
    public string LegalName { get; init; } = string.Empty;
}

/// <summary>A product as the weighbridge sees it: the material fraction it sells (whose densities convert) and its sale unit.</summary>
public sealed record ProductSummary(Guid Id, string Name, Guid MaterialId, string SaleUnit);

/// <summary>The company's customers and products, for other modules; read in the caller's unit of work (RLS).</summary>
public interface ISalesDirectory
{
    /// <summary>The customer, or null when there is none in this company.</summary>
    Task<CustomerSummary?> CustomerAsync(Guid customerId, CancellationToken cancellationToken);

    /// <summary>The product, or null when there is none in this company.</summary>
    Task<ProductSummary?> ProductAsync(Guid productId, CancellationToken cancellationToken);
}
