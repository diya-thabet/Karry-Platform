using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Sales.Domain;

public readonly record struct SalesOrderId(Guid Value) : IEntityId<SalesOrderId>
{
    public static SalesOrderId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>
/// Where an order stands as stored (ADR-0051 §5): open until someone marks it fulfilled or cancels it. "In progress" is
/// read, not stored: an open order with a delivered quantity (the weighbridge's effective tickets).
/// </summary>
public enum SalesOrderStatus
{
    Open = 1,
    Fulfilled = 2,
    Cancelled = 3,
}

/// <summary>
/// What an order asks for (US-P3-SAL-03 AC1): the customer, the site that loads it, the product, the quantity in the unit
/// the customer is invoiced in (<c>t</c> or <c>m3-loose</c>), the delivery window (site days, both included), and the
/// customer's own reference, if any.
/// </summary>
public sealed record OrderTerms
{
    public required Guid CustomerId { get; init; }

    public required Guid SiteId { get; init; }

    public required Guid ProductId { get; init; }

    public required decimal Quantity { get; init; }

    /// <summary><c>t</c> or <c>m3-loose</c>: the customer's invoicing basis when the order was written.</summary>
    public required string Unit { get; init; }

    public required DateOnly DeliverFrom { get; init; }

    public required DateOnly DeliverTo { get; init; }

    public string? Reference { get; init; }
}

[EventType("sales.order_created.v1")]
[AuditSubject("sales_order", nameof(OrderId), Site = nameof(SiteId))]
public sealed record SalesOrderCreated : DomainEvent
{
    public required Guid OrderId { get; init; }

    public required Guid SiteId { get; init; }

    public required OrderTerms Terms { get; init; }

    public string? Actor { get; init; }
}

[EventType("sales.order_changed.v1")]
[AuditSubject("sales_order", nameof(OrderId), Site = nameof(SiteId))]
public sealed record SalesOrderChanged : DomainEvent
{
    public required Guid OrderId { get; init; }

    public required Guid SiteId { get; init; }

    public required OrderTerms Before { get; init; }

    public required OrderTerms After { get; init; }

    public string? Actor { get; init; }
}

/// <summary>Someone marked the order fulfilled, or cancelled it with a reason (<see cref="Reason"/>).</summary>
[EventType("sales.order_closed.v1")]
[AuditSubject("sales_order", nameof(OrderId), Site = nameof(SiteId))]
public sealed record SalesOrderClosed : DomainEvent
{
    public required Guid OrderId { get; init; }

    public required Guid SiteId { get; init; }

    /// <summary><c>fulfilled</c> or <c>cancelled</c>.</summary>
    public required string Status { get; init; }

    public string? Reason { get; init; }

    public string? Actor { get; init; }
}

/// <summary>The rules of a sales order (ADR-0051 §5): a quantity, a window, and changes only while open.</summary>
public static class OrderRules
{
    public const int ReferenceMaxLength = 60;

    public const int ReasonMaxLength = 500;

    /// <summary>The largest quantity an order may ask for, in its unit.</summary>
    public const decimal MaxQuantity = 1_000_000m;

    public static readonly Error QuantityInvalid = Error.Validation(
        "sales.order_quantity_invalid", $"The quantity is more than 0 and at most {MaxQuantity:0}, with 3 decimals at most.");

    public static readonly Error WindowInvalid = Error.Validation("sales.order_window_invalid", "The delivery window ends on or after the day it starts.");

    public static readonly Error ReferenceInvalid = Error.Validation(
        "sales.order_reference_invalid", $"The customer's reference is at most {ReferenceMaxLength} characters.");

    public static readonly Error ReasonInvalid = Error.Validation(
        "sales.order_reason_invalid", $"Say why the order is cancelled (1 to {ReasonMaxLength} characters).");

    public static readonly Error PartiesFixed = Error.Validation(
        "sales.order_parties_fixed", "An order keeps its customer and its site: cancel it and write a new one.");

    public static readonly Error Closed = Error.Conflict("sales.order_closed", "This order is fulfilled or cancelled: it no longer changes.");

    /// <summary>Null when the terms hold: a quantity (more than 0, at most the maximum, to the kilogram), a window, a short reference.</summary>
    public static Error? Problem(OrderTerms terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        var quantity = terms.Quantity;
        if (quantity is <= 0 or > MaxQuantity)
        {
            return QuantityInvalid;
        }

        if (decimal.Round(quantity, 3) != quantity)
        {
            return QuantityInvalid;
        }

        if (terms.DeliverTo < terms.DeliverFrom)
        {
            return WindowInvalid;
        }

        return terms.Reference is { Length: > ReferenceMaxLength } ? ReferenceInvalid : null;
    }
}

/// <summary>Who changes an order or the settings, and the clock that dates the change.</summary>
public sealed record Acting
{
    public required TimeProvider Clock { get; init; }

    /// <summary>The person's subject, as the ledger names them.</summary>
    public string? Actor { get; init; }
}

/// <summary>
/// A customer's order at a site (US-P3-SAL-03, ADR-0051 §5): tickets name it, and its progress is the sum of their
/// effective quantities. Changed only while open; marked fulfilled or cancelled by a person, never by itself (a quarry
/// often delivers a little past an order on purpose). Tenant-owned (RLS), never deleted.
/// </summary>
public sealed class SalesOrder : AggregateRoot<SalesOrderId>, ITenantOwned
{
    private SalesOrder(SalesOrderId id)
        : base(id)
    {
    }

    // EF Core
    private SalesOrder()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public OrderTerms Terms { get; private set; } = null!;

    public SalesOrderStatus Status { get; private set; }

    public string? CancelReason { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    /// <summary>The record version (PostgreSQL <c>xmin</c>), sent back as <c>If-Match</c>.</summary>
    public uint Version { get; private set; }

    public static Result<SalesOrder> Create(Acting by, TenantId tenant, OrderTerms terms)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(terms);
        if (OrderRules.Problem(terms) is { } problem)
        {
            return problem;
        }

        var now = by.Clock.GetUtcNow();
        var order = new SalesOrder(EntityId.New<SalesOrderId>(by.Clock))
        {
            TenantId = tenant,
            Terms = terms,
            Status = SalesOrderStatus.Open,
            CreatedAt = now,
            ChangedAt = now,
        };
        order.Raise(new SalesOrderCreated { OrderId = order.Id.Value, SiteId = terms.SiteId, Terms = terms, Actor = by.Actor, OccurredAt = now });
        return order;
    }

    /// <summary>New terms for an open order; nothing changes when they are the same.</summary>
    public Error? Change(Acting by, OrderTerms terms)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(terms);
        var problem = Status == SalesOrderStatus.Open ? OrderRules.Problem(terms) : OrderRules.Closed;
        if (problem is not null || terms == Terms)
        {
            return problem;
        }

        var before = Terms;
        (Terms, ChangedAt) = (terms, by.Clock.GetUtcNow());
        Raise(new SalesOrderChanged { OrderId = Id.Value, SiteId = terms.SiteId, Before = before, After = terms, Actor = by.Actor, OccurredAt = ChangedAt });
        return null;
    }

    /// <summary>Marked fulfilled by a person (US-P3-SAL-03): the desk no longer offers it.</summary>
    public Error? Fulfil(Acting by) => Close(by, SalesOrderStatus.Fulfilled);

    /// <summary>Cancelled with a reason: the desk no longer offers it, and the server refuses a new ticket naming it.</summary>
    public Error? Cancel(Acting by, string? reason)
    {
        var trimmed = reason?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > OrderRules.ReasonMaxLength)
        {
            return OrderRules.ReasonInvalid;
        }

        if (Status != SalesOrderStatus.Open)
        {
            return OrderRules.Closed;
        }

        CancelReason = trimmed;
        return Close(by, SalesOrderStatus.Cancelled);
    }

    /// <summary>Closes an open order; a cancellation's reason is set just before.</summary>
    private Error? Close(Acting by, SalesOrderStatus status)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (Status != SalesOrderStatus.Open)
        {
            return OrderRules.Closed;
        }

        (Status, ChangedAt) = (status, by.Clock.GetUtcNow());
        Raise(new SalesOrderClosed
        {
            OrderId = Id.Value,
            SiteId = Terms.SiteId,
            Status = status.ToString().ToLowerInvariant(),
            Reason = CancelReason,
            Actor = by.Actor,
            OccurredAt = ChangedAt,
        });
        return null;
    }
}

[EventType("sales.order_tolerance_set.v1")]
[AuditSubject("sales_settings", nameof(TenantKey))]
public sealed record OrderToleranceSet : DomainEvent
{
    public required Guid TenantKey { get; init; }

    public required decimal Before { get; init; }

    public required decimal After { get; init; }

    public string? Actor { get; init; }
}

/// <summary>
/// The company's sales settings (ADR-0051 §5): how far past its quantity an order may go before the desk warns and the
/// ticket is flagged <c>ORDER_OVER_TOLERANCE</c>, in percent (10 by default). One row per company, made on first change.
/// </summary>
public sealed class SalesSettings : AggregateRoot<TenantId>, ITenantOwned
{
    public const decimal DefaultTolerancePercent = 10m;

    public static readonly Error ToleranceInvalid = Error.Validation(
        "sales.order_tolerance_invalid", "The over-delivery tolerance is a percent from 0 to 100, with 1 decimal at most.");

    private SalesSettings(TenantId tenant)
        : base(tenant)
    {
        TenantId = tenant;
    }

    // EF Core
    private SalesSettings()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public decimal OrderTolerancePercent { get; private set; } = DefaultTolerancePercent;

    public uint Version { get; private set; }

    /// <summary>The company's settings before anyone changed them.</summary>
    public static SalesSettings Defaults(TenantId tenant) => new(tenant);

    public Error? SetTolerance(Acting by, decimal percent)
    {
        ArgumentNullException.ThrowIfNull(by);
        var inRange = percent is >= 0 and <= 100;
        if (!inRange || decimal.Round(percent, 1) != percent)
        {
            return ToleranceInvalid;
        }

        if (percent == OrderTolerancePercent)
        {
            return null;
        }

        Raise(new OrderToleranceSet { TenantKey = TenantId.Value, Before = OrderTolerancePercent, After = percent, Actor = by.Actor, OccurredAt = by.Clock.GetUtcNow() });
        OrderTolerancePercent = percent;
        return null;
    }

    /// <summary>
    /// Whether <paramref name="delivered"/> (the ticket being weighed included, at the desk) takes the order past its
    /// quantity and this tolerance (TC-P3-SAL-005): a warning at the desk, a flag on the ticket, never a refusal.
    /// Exactly at the tolerance is not past it.
    /// </summary>
    public bool Exceeded(OrderTerms terms, decimal delivered)
    {
        return delivered > Limit(terms);
    }

    /// <summary>The most an order may take before it is past its tolerance: the quantity and this percent more.</summary>
    public decimal Limit(OrderTerms terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        return terms.Quantity * (1 + (OrderTolerancePercent / 100m));
    }
}
