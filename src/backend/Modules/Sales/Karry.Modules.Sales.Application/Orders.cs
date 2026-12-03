using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Sales.Domain;
using Karry.Modules.Weighbridge.Contracts;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Sales.Application;

/// <summary>
/// An order as the API receives it (US-P3-SAL-03 AC1). The unit is not sent: it is the customer's invoicing basis when
/// the order is written. On a change, the customer and the site stay as they are: sent, they must be the order's own.
/// </summary>
public sealed record OrderInput
{
    public Guid? CustomerId { get; init; }

    public Guid? SiteId { get; init; }

    public Guid? ProductId { get; init; }

    public decimal? Quantity { get; init; }

    public DateOnly? DeliverFrom { get; init; }

    public DateOnly? DeliverTo { get; init; }

    public string? Reference { get; init; }
}

public sealed record CancelOrderInput(string? Reason);

public sealed record ToleranceInput(decimal? OrderTolerancePercent);

/// <summary>Which orders to list: a site's, a customer's, by stored status (<c>open</c>, <c>fulfilled</c>, <c>cancelled</c>).</summary>
public sealed record OrderQuery(Guid? SiteId, Guid? CustomerId, SalesOrderStatus? Status);

/// <summary>
/// An order with its progress: what its counted tickets delivered, in the order's unit, and whether that is past the
/// company's tolerance. Its status reads <c>in_progress</c> when it is open and a ticket counts for it.
/// </summary>
public sealed record OrderView(SalesOrder Order, OrderDelivered? Delivered, decimal TolerancePercent)
{
    public int Tickets => Delivered?.Tickets ?? 0;

    public decimal DeliveredQuantity => Delivered is not { } delivered ? 0m
        : Order.Terms.Unit == OrderUnits.CubicMetresLoose ? delivered.CubicMetresLoose : delivered.Tonnes;

    public string Status => Order.Status switch
    {
        SalesOrderStatus.Open when Tickets > 0 => "in_progress",
        _ => Order.Status.ToString().ToLowerInvariant(),
    };

    public bool OverTolerance => OrderRules.OverTolerance(Order.Terms.Quantity, DeliveredQuantity, 0m, TolerancePercent);
}

/// <summary>The units an order is written in: the customer's invoicing basis.</summary>
public static class OrderUnits
{
    public const string Tonnes = "t";

    public const string CubicMetresLoose = "m3-loose";
}

/// <summary>Persistence port of orders and of the company's sales settings (the caller's unit of work, RLS).</summary>
public interface ISalesOrderStore
{
    Task<SalesOrder?> FindAsync(SalesOrderId id, CancellationToken cancellationToken);

    /// <summary>The matching orders, the latest delivery window first.</summary>
    Task<IReadOnlyList<SalesOrder>> ListAsync(OrderQuery query, CancellationToken cancellationToken);

    /// <summary>Saves with its events; false, with nothing saved, when the order changed since it was loaded.</summary>
    Task<bool> TrySaveAsync(SalesOrder order, CancellationToken cancellationToken);

    /// <summary>The company's settings, or null before anyone changed them.</summary>
    Task<SalesSettings?> SettingsAsync(CancellationToken cancellationToken);

    /// <summary>Saves the settings with their event; false on a version conflict.</summary>
    Task<bool> TrySaveSettingsAsync(SalesSettings settings, CancellationToken cancellationToken);
}

/// <summary>Who acts, for which company, and when: what every Sales change needs.</summary>
public sealed class SalesCaller(ICallerAccess caller, ITenantContext tenant, TimeProvider clock)
{
    public string? Subject => caller.Subject;

    public TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Sales needs a tenant.");

    public TimeProvider Clock => clock;
}

/// <summary>
/// Checks what an order names (ADR-0051 §5): a site of the company, a customer of the company who may load there, an
/// active product. Under RLS another company's records are simply not found.
/// </summary>
public sealed class OrderTermsCheck(ICustomerStore customers, IProductStore products, ISiteDirectory sites)
{
    public static readonly Error Incomplete = Error.Validation(
        "sales.order_incomplete", "An order names a customer, a site, a product, a quantity and a delivery window.");

    public static readonly Error SiteUnknown = Error.Validation("sales.order_site_unknown", "The site is not a site of this company.");

    public static readonly Error CustomerUnknown = Error.Validation(
        "sales.order_customer_unknown", "The customer is not a customer of this company, or may not load at this site.");

    public static readonly Error ProductUnknown = Error.Validation("sales.order_product_unknown", "The product is not an active product of this company.");

    /// <summary>New terms: the unit is the customer's invoicing basis today.</summary>
    public async Task<Result<OrderTerms>> NewAsync(OrderInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input is not { CustomerId: { } customerId, SiteId: { } siteId })
        {
            return Incomplete;
        }

        if (await sites.FindAsync(siteId, cancellationToken).ConfigureAwait(false) is null)
        {
            return SiteUnknown;
        }

        var customer = await customers.FindAsync(new CustomerId(customerId), cancellationToken).ConfigureAwait(false);
        if (customer is null || !LoadsAt(customer.AllowedSiteIds, siteId))
        {
            return CustomerUnknown;
        }

        return await TermsAsync(input, new OrderParties(customerId, siteId, CustomerRules.BasisCode(customer.Basis)), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Changed terms of <paramref name="order"/>: the same customer, site and unit.</summary>
    public Task<Result<OrderTerms>> ChangedAsync(SalesOrder order, OrderInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(input);
        var kept = new OrderParties(order.Terms.CustomerId, order.Terms.SiteId, order.Terms.Unit);
        return kept.Allows(input) ? TermsAsync(input, kept, cancellationToken) : Task.FromResult<Result<OrderTerms>>(OrderRules.PartiesFixed);
    }

    private async Task<Result<OrderTerms>> TermsAsync(OrderInput input, OrderParties parties, CancellationToken cancellationToken)
    {
        if (input is not { ProductId: { } productId, Quantity: { } quantity, DeliverFrom: { } from, DeliverTo: { } to })
        {
            return Incomplete;
        }

        if (await products.FindAsync(new ProductId(productId), cancellationToken).ConfigureAwait(false) is not { Status: ProductStatus.Active })
        {
            return ProductUnknown;
        }

        return new OrderTerms
        {
            CustomerId = parties.CustomerId,
            SiteId = parties.SiteId,
            ProductId = productId,
            Quantity = quantity,
            Unit = parties.Unit,
            DeliverFrom = from,
            DeliverTo = to,
            Reference = string.IsNullOrWhiteSpace(input.Reference) ? null : input.Reference.Trim(),
        };
    }

    /// <summary>No allowed site listed means every site (US-P3-SAL-01).</summary>
    private static bool LoadsAt(IReadOnlyList<Guid> allowed, Guid siteId) => allowed.Count == 0 || allowed.Contains(siteId);

    private sealed record OrderParties(Guid CustomerId, Guid SiteId, string Unit)
    {
        public bool Allows(OrderInput input) => Same(input.CustomerId, CustomerId) && Same(input.SiteId, SiteId);

        private static bool Same(Guid? sent, Guid kept) => sent is not { } value || value == kept;
    }
}

/// <summary>US-P3-SAL-03: the company's orders, their progress from the weighbridge, and the over-delivery tolerance.</summary>
public sealed class SalesOrderOperations(ISalesOrderStore store, OrderTermsCheck check, IOrderProgress progress, SalesCaller caller)
{
    public static readonly Error NotFound = Error.NotFound("sales.order_not_found", "No such order in this company.");

    public async Task<IReadOnlyList<OrderView>> ListAsync(OrderQuery query, CancellationToken cancellationToken) =>
        await ViewsAsync(await store.ListAsync(query, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    public async Task<Result<OrderView>> GetAsync(SalesOrderId id, CancellationToken cancellationToken) =>
        await store.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } order ? await ViewAsync(order, cancellationToken).ConfigureAwait(false) : NotFound;

    public async Task<Result<OrderView>> CreateAsync(OrderInput input, CancellationToken cancellationToken)
    {
        var terms = await check.NewAsync(input, cancellationToken).ConfigureAwait(false);
        if (!terms.IsSuccess)
        {
            return terms.Error;
        }

        var order = SalesOrder.Create(caller.Clock, caller.Tenant, terms.Value, caller.Subject);
        if (!order.IsSuccess)
        {
            return order.Error;
        }

        return await SavedAsync(order.Value, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>New terms; with <paramref name="expectedVersion"/> (<c>If-Match</c>) only the edited version changes (H-C1).</summary>
    public async Task<Result<OrderView>> ChangeAsync(SalesOrderId id, OrderInput input, CancellationToken cancellationToken, uint? expectedVersion = null)
    {
        var order = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (order is null)
        {
            return NotFound;
        }

        if (!RecordVersions.Matches(order.Version, expectedVersion))
        {
            return RecordVersions.Conflict;
        }

        var terms = await check.ChangedAsync(order, input, cancellationToken).ConfigureAwait(false);
        var problem = terms.IsSuccess ? order.Change(caller.Clock, terms.Value, caller.Subject) : terms.Error;
        return await SavedAsync(order, problem, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Marked fulfilled by a person: the status never changes by itself (ADR-0051 §5).</summary>
    public Task<Result<OrderView>> FulfilAsync(SalesOrderId id, CancellationToken cancellationToken) =>
        CloseAsync(id, order => order.Fulfil(caller.Clock, caller.Subject), cancellationToken);

    public Task<Result<OrderView>> CancelAsync(SalesOrderId id, CancelOrderInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return CloseAsync(id, order => order.Cancel(caller.Clock, input.Reason, caller.Subject), cancellationToken);
    }

    /// <summary>The company's settings, its defaults before anyone changed them.</summary>
    public async Task<SalesSettings> SettingsAsync(CancellationToken cancellationToken) =>
        await store.SettingsAsync(cancellationToken).ConfigureAwait(false) ?? SalesSettings.Defaults(caller.Tenant);

    public async Task<Result<SalesSettings>> SetToleranceAsync(ToleranceInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var settings = await SettingsAsync(cancellationToken).ConfigureAwait(false);
        var before = settings.OrderTolerancePercent;
        if (settings.SetTolerance(input.OrderTolerancePercent ?? -1m, caller.Subject, caller.Clock) is { } problem)
        {
            return problem;
        }

        if (settings.OrderTolerancePercent != before && !await store.TrySaveSettingsAsync(settings, cancellationToken).ConfigureAwait(false))
        {
            return RecordVersions.Conflict;
        }

        return settings;
    }

    private async Task<Result<OrderView>> CloseAsync(SalesOrderId id, Func<SalesOrder, Error?> close, CancellationToken cancellationToken)
    {
        var order = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        return order is null ? NotFound : await SavedAsync(order, close(order), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The order saved when it raised a change, or the problem; a concurrent change is a conflict.</summary>
    private async Task<Result<OrderView>> SavedAsync(SalesOrder order, Error? problem, CancellationToken cancellationToken)
    {
        if (problem is not null)
        {
            return problem;
        }

        if (order.DomainEvents.Count > 0 && !await store.TrySaveAsync(order, cancellationToken).ConfigureAwait(false))
        {
            return RecordVersions.Conflict;
        }

        return await ViewAsync(order, cancellationToken).ConfigureAwait(false);
    }

    private async Task<OrderView> ViewAsync(SalesOrder order, CancellationToken cancellationToken) =>
        (await ViewsAsync([order], cancellationToken).ConfigureAwait(false))[0];

    private async Task<IReadOnlyList<OrderView>> ViewsAsync(IReadOnlyList<SalesOrder> orders, CancellationToken cancellationToken)
    {
        var delivered = await progress.DeliveredAsync([.. orders.Select(o => o.Id.Value)], cancellationToken).ConfigureAwait(false);
        var tolerance = (await SettingsAsync(cancellationToken).ConfigureAwait(false)).OrderTolerancePercent;
        return [.. orders.Select(o => new OrderView(o, delivered.GetValueOrDefault(o.Id.Value), tolerance))];
    }
}
