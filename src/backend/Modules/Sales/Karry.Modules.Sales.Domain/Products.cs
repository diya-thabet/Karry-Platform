using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Sales.Domain;

public readonly record struct ProductId(Guid Value) : IEntityId<ProductId>
{
    public static ProductId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

public enum ProductStatus
{
    Active = 1,

    /// <summary>No longer sold: kept for the tickets and price lists that name it, out of the default lists and of new prices.</summary>
    Archived = 2,
}

/// <summary>What a product is, as entered and as stored in the ledger.</summary>
public sealed record ProductDetails(string Name, Guid MaterialId, InvoicingBasis SaleUnit);

/// <summary>A product to create: its code (given once), its checked details and who creates it.</summary>
public sealed record NewProduct(string Code, ProductDetails Details, string? Actor);

[EventType("sales.product_created.v1")]
[AuditSubject("product", nameof(ProductId))]
public sealed record ProductCreated(Guid ProductId, string Code, ProductDetails Product, string? Actor) : DomainEvent;

[EventType("sales.product_changed.v1")]
[AuditSubject("product", nameof(ProductId))]
public sealed record ProductChanged(Guid ProductId, string Code, ProductDetails Before, ProductDetails After, string? Actor) : DomainEvent;

[EventType("sales.product_archived.v1")]
[AuditSubject("product", nameof(ProductId))]
public sealed record ProductArchived(Guid ProductId, string Code, string? Actor) : DomainEvent;

[EventType("sales.product_restored.v1")]
[AuditSubject("product", nameof(ProductId))]
public sealed record ProductRestored(Guid ProductId, string Code, string? Actor) : DomainEvent;

/// <summary>
/// Something the company sells (US-P3-SAL-02 AC1): a material fraction and the unit it is sold in (tonnes, or m³ loose
/// derived from the ticket's mass). Tenant-owned (RLS); archived, never deleted.
/// </summary>
public sealed class Product : AggregateRoot<ProductId>, ITenantOwned
{
    private Product(ProductId id, TenantId tenantId, NewProduct product, DateTimeOffset at)
        : base(id)
    {
        TenantId = tenantId;
        Code = product.Code;
        Apply(product.Details);
        Status = ProductStatus.Active;
        CreatedAt = at;
        ChangedAt = at;
    }

    // EF Core
    private Product()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    /// <summary>Short code on tickets and price lists (e.g. "G-8/16"), unique in the company for ever.</summary>
    public string Code { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    /// <summary>The material (a fraction, Materials module) the product is.</summary>
    public Guid MaterialId { get; private set; }

    public InvoicingBasis SaleUnit { get; private set; }

    public ProductStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    /// <summary>The record version (PostgreSQL <c>xmin</c>), sent back as <c>If-Match</c> (H-C1).</summary>
    public uint Version { get; private set; }

    public ProductDetails Details => new(Name, MaterialId, SaleUnit);

    public static Product Create(TimeProvider clock, TenantId tenant, NewProduct created)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(created);
        var at = clock.GetUtcNow();
        var product = new Product(EntityId.New<ProductId>(clock), tenant, created, at);
        product.Raise(new ProductCreated(product.Id.Value, created.Code, created.Details, created.Actor) { OccurredAt = at });
        return product;
    }

    /// <summary>New details; false when nothing changed. The code never changes.</summary>
    public bool Change(TimeProvider clock, ProductDetails details, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(details);
        var before = Details;
        if (before == details)
        {
            return false;
        }

        Apply(details);
        ChangedAt = clock.GetUtcNow();
        Raise(new ProductChanged(Id.Value, Code, before, details, actor) { OccurredAt = ChangedAt });
        return true;
    }

    public bool Archive(TimeProvider clock, string? actor) =>
        MoveTo(clock, ProductStatus.Archived, at => new ProductArchived(Id.Value, Code, actor) { OccurredAt = at });

    public bool Restore(TimeProvider clock, string? actor) =>
        MoveTo(clock, ProductStatus.Active, at => new ProductRestored(Id.Value, Code, actor) { OccurredAt = at });

    /// <summary>Moves to <paramref name="status"/> and raises what happened; false when the product already is so.</summary>
    private bool MoveTo(TimeProvider clock, ProductStatus status, Func<DateTimeOffset, DomainEvent> happened)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status == status)
        {
            return false;
        }

        Status = status;
        ChangedAt = clock.GetUtcNow();
        Raise(happened(ChangedAt));
        return true;
    }

    private void Apply(ProductDetails details)
    {
        Name = details.Name;
        MaterialId = details.MaterialId;
        SaleUnit = details.SaleUnit;
    }
}
