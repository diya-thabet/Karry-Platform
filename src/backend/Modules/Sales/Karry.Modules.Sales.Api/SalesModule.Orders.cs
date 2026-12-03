using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Sales.Application;
using Karry.Modules.Sales.Domain;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Sales.Api;

/// <summary>Sales orders (US-P3-SAL-03, ADR-0051 §5): written, changed while open, fulfilled or cancelled by a person; progress from the weighbridge.</summary>
public sealed partial class SalesModule
{
    private static void MapOrders(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/orders", ListOrdersAsync)
            .RequirePermission(SalesPermissions.OrdersRead)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("ListOrders");

        endpoints.MapGet("/orders/{orderId:guid}", GetOrderAsync)
            .RequirePermission(SalesPermissions.OrdersRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetOrder");

        endpoints.MapPost("/orders", CreateOrderAsync)
            .RequirePermission(SalesPermissions.OrdersManage)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("CreateOrder");

        endpoints.MapPut("/orders/{orderId:guid}", ChangeOrderAsync)
            .RequirePermission(SalesPermissions.OrdersManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ChangeOrder");

        endpoints.MapPost("/orders/{orderId:guid}/fulfil", FulfilOrderAsync)
            .RequirePermission(SalesPermissions.OrdersManage)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("FulfilOrder");

        endpoints.MapPost("/orders/{orderId:guid}/cancel", CancelOrderAsync)
            .RequirePermission(SalesPermissions.OrdersManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("CancelOrder");

        endpoints.MapGet("/settings", GetSalesSettingsAsync)
            .RequirePermission(SalesPermissions.OrdersRead)
            .WithName("GetSalesSettings");

        endpoints.MapPut("/settings/order-tolerance", SetOrderToleranceAsync)
            .RequirePermission(SalesPermissions.OrdersManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SetOrderTolerance");
    }

    private static readonly Dictionary<string, SalesOrderStatus> OrderStatuses = new(StringComparer.Ordinal)
    {
        ["open"] = SalesOrderStatus.Open,
        ["fulfilled"] = SalesOrderStatus.Fulfilled,
        ["cancelled"] = SalesOrderStatus.Cancelled,
    };

    private static readonly Error StatusUnknown = Error.Validation("sales.order_status_unknown", "The status is open, fulfilled or cancelled.");

    private static async Task<Results<Ok<OrderListResponse>, ProblemHttpResult>> ListOrdersAsync([AsParameters] OrderListCall call)
    {
        SalesOrderStatus? wanted = null;
        if (!string.IsNullOrEmpty(call.Status))
        {
            if (!OrderStatuses.TryGetValue(call.Status, out var known))
            {
                return StatusUnknown.ToProblem();
            }

            wanted = known;
        }

        var list = await call.Orders.ListAsync(new OrderQuery(call.SiteId, call.CustomerId, wanted), call.CancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new OrderListResponse([.. list.Select(OrderResponse.From)]));
    }

    private static async Task<Results<Ok<OrderResponse>, ProblemHttpResult>> GetOrderAsync([AsParameters] OrderCall call) =>
        Respond(await call.Orders.GetAsync(call.Id(), call.CancellationToken).ConfigureAwait(false), call.Response);

    private static async Task<Results<Created<OrderResponse>, ProblemHttpResult>> CreateOrderAsync(
        OrderInput request, [FromServices] SalesOrderOperations orders, CancellationToken cancellationToken)
    {
        var result = await orders.CreateAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/sales/orders/{result.Value.Order.Id}", OrderResponse.From(result.Value))
            : result.Error.ToProblem();
    }

    /// <summary><c>If-Match</c>: the <c>ETag</c> (or <c>version</c>) the form was filled from; a newer order is a 409 (H-C1).</summary>
    private static async Task<Results<Ok<OrderResponse>, ProblemHttpResult>> ChangeOrderAsync(
        [AsParameters] OrderCall call, OrderInput request, [FromHeader(Name = "If-Match")] string? ifMatch)
    {
        var expected = RecordVersionHttp.Expected(ifMatch);
        return expected.IsSuccess
            ? Respond(await call.Orders.ChangeAsync(call.Id(), request, call.CancellationToken, expected.Value).ConfigureAwait(false), call.Response)
            : expected.Error.ToProblem();
    }

    private static async Task<Results<Ok<OrderResponse>, ProblemHttpResult>> FulfilOrderAsync([AsParameters] OrderCall call) =>
        Respond(await call.Orders.FulfilAsync(call.Id(), call.CancellationToken).ConfigureAwait(false), call.Response);

    private static async Task<Results<Ok<OrderResponse>, ProblemHttpResult>> CancelOrderAsync([AsParameters] OrderCall call, CancelOrderInput request) =>
        Respond(await call.Orders.CancelAsync(call.Id(), request, call.CancellationToken).ConfigureAwait(false), call.Response);

    private static async Task<Ok<SalesSettingsResponse>> GetSalesSettingsAsync([FromServices] SalesOrderOperations orders, CancellationToken cancellationToken) =>
        TypedResults.Ok(SalesSettingsResponse.From(await orders.SettingsAsync(cancellationToken).ConfigureAwait(false)));

    private static async Task<Results<Ok<SalesSettingsResponse>, ProblemHttpResult>> SetOrderToleranceAsync(
        ToleranceInput request, [FromServices] SalesOrderOperations orders, CancellationToken cancellationToken)
    {
        var result = await orders.SetToleranceAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(SalesSettingsResponse.From(result.Value)) : result.Error.ToProblem();
    }

    private static Results<Ok<OrderResponse>, ProblemHttpResult> Respond(Result<OrderView> result, HttpResponse response)
    {
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        response.SetETag(result.Value.Order.Version);
        return TypedResults.Ok(OrderResponse.From(result.Value));
    }
}

/// <summary>What every call on one order needs: the order addressed, the response (its <c>ETag</c>), the operations.</summary>
internal sealed class OrderCall
{
    [FromRoute(Name = "orderId")]
    public Guid OrderId { get; init; }

    public HttpResponse Response { get; init; } = null!;

    [FromServices]
    public SalesOrderOperations Orders { get; init; } = null!;

    public CancellationToken CancellationToken { get; init; }

    public SalesOrderId Id() => new(OrderId);
}

/// <summary>The list's filters: a site, a customer, a stored status (<c>open</c>, <c>fulfilled</c>, <c>cancelled</c>).</summary>
internal sealed class OrderListCall
{
    [FromQuery(Name = "siteId")]
    public Guid? SiteId { get; init; }

    [FromQuery(Name = "customerId")]
    public Guid? CustomerId { get; init; }

    [FromQuery(Name = "status")]
    public string? Status { get; init; }

    [FromServices]
    public SalesOrderOperations Orders { get; init; } = null!;

    public CancellationToken CancellationToken { get; init; }
}

public sealed record OrderListResponse(IReadOnlyList<OrderResponse> Items);

/// <summary>
/// An order with its progress. <c>Status</c> is <c>open</c>, <c>in_progress</c> (open, with a counted ticket),
/// <c>fulfilled</c> or <c>cancelled</c>; <c>Delivered</c> is in the order's <c>Unit</c>, reversals included.
/// </summary>
public sealed record OrderResponse
{
    public required Guid Id { get; init; }

    public required Guid CustomerId { get; init; }

    public required Guid SiteId { get; init; }

    public required Guid ProductId { get; init; }

    public required decimal Quantity { get; init; }

    /// <summary><c>t</c> or <c>m3-loose</c>.</summary>
    public required string Unit { get; init; }

    public required DateOnly DeliverFrom { get; init; }

    public required DateOnly DeliverTo { get; init; }

    public string? Reference { get; init; }

    public required string Status { get; init; }

    public string? CancelReason { get; init; }

    public required decimal Delivered { get; init; }

    public required int Tickets { get; init; }

    /// <summary>Delivered past the quantity and the company's tolerance (a warning, never a refusal).</summary>
    public required bool OverTolerance { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset ChangedAt { get; init; }

    public required string Version { get; init; }

    public static OrderResponse From(OrderView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var (order, terms) = (view.Order, view.Order.Terms);
        return new()
        {
            Id = order.Id.Value,
            CustomerId = terms.CustomerId,
            SiteId = terms.SiteId,
            ProductId = terms.ProductId,
            Quantity = terms.Quantity,
            Unit = terms.Unit,
            DeliverFrom = terms.DeliverFrom,
            DeliverTo = terms.DeliverTo,
            Reference = terms.Reference,
            Status = view.Status,
            CancelReason = order.CancelReason,
            Delivered = view.DeliveredQuantity,
            Tickets = view.Tickets,
            OverTolerance = view.OverTolerance,
            CreatedAt = order.CreatedAt,
            ChangedAt = order.ChangedAt,
            Version = RecordVersionHttp.ETag(order.Version),
        };
    }
}

/// <summary>The company's sales settings: the over-delivery tolerance of orders, in percent.</summary>
public sealed record SalesSettingsResponse(decimal OrderTolerancePercent)
{
    public static SalesSettingsResponse From(SalesSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new(settings.OrderTolerancePercent);
    }
}
