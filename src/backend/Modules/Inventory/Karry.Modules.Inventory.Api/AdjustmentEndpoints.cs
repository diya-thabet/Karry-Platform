using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Inventory.Api;

/// <summary>Corrections of a store's stock: submitted by one person, approved by another (US-P5-INV-07).</summary>
internal static class AdjustmentEndpoints
{
    private const string Adjustments = "/warehouses/{warehouseId:guid}/adjustments";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Adjustments, ListAsync)
            .RequirePermission(InventoryPermissions.StockRead)
            .RequiresFeature(Features.Inventory)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListStockAdjustments");
        Writing(endpoints.MapPost(Adjustments, SubmitAsync), InventoryPermissions.StockAdjust, "SubmitStockAdjustment");
        Writing(endpoints.MapPost(Adjustments + "/{adjustmentId:guid}/approve", ApproveAsync), InventoryPermissions.StockApproveAdjustment, "ApproveStockAdjustment");
        Writing(endpoints.MapPost(Adjustments + "/{adjustmentId:guid}/reject", RejectAsync), InventoryPermissions.StockApproveAdjustment, "RejectStockAdjustment");
    }

    private static void Writing(RouteHandlerBuilder endpoint, string permission, string name) => endpoint
        .RequirePermission(permission)
        .RequiresFeature(Features.Inventory)
        .RequireIdempotencyKey()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .WithName(name);

    private static async Task<Results<Ok<StockAdjustmentListResponse>, ProblemHttpResult>> ListAsync(
        Guid warehouseId, [FromServices] StockAdjusting adjusting, CancellationToken cancellationToken)
    {
        var result = await adjusting.ListAsync(new WarehouseId(warehouseId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new StockAdjustmentListResponse([.. result.Value.Select(StockAdjustmentResponse.Of)])) : result.Error.ToProblem();
    }

    private static async Task<Results<Created<StockAdjustmentResponse>, ProblemHttpResult>> SubmitAsync(
        Guid warehouseId, StockAdjustmentRequest request, [FromServices] StockAdjusting adjusting, CancellationToken cancellationToken)
    {
        var result = await adjusting.SubmitAsync(new WarehouseId(warehouseId), request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/inventory/warehouses/{warehouseId}/adjustments", StockAdjustmentResponse.Of(result.Value))
            : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<StockAdjustmentResponse>, ProblemHttpResult>> ApproveAsync(
        [AsParameters] AdjustmentRoute route, [FromServices] StockAdjusting adjusting, CancellationToken cancellationToken) =>
        Answer(await adjusting.ApproveAsync(route.Store, route.Adjustment, cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Ok<StockAdjustmentResponse>, ProblemHttpResult>> RejectAsync(
        [AsParameters] AdjustmentRoute route, RejectionRequest request, [FromServices] StockAdjusting adjusting, CancellationToken cancellationToken) =>
        Answer(await adjusting.RejectAsync(route.Store, route.Adjustment, request.Reason, cancellationToken).ConfigureAwait(false));

    private static Results<Ok<StockAdjustmentResponse>, ProblemHttpResult> Answer(Result<StoreAdjustment> result) =>
        result.IsSuccess ? TypedResults.Ok(StockAdjustmentResponse.Of(result.Value)) : result.Error.ToProblem();
}

/// <summary>The store and the adjustment a route names.</summary>
internal sealed record AdjustmentRoute(Guid WarehouseId, Guid AdjustmentId)
{
    public WarehouseId Store => new(WarehouseId);

    public StockAdjustmentId Adjustment => new(AdjustmentId);
}

public sealed record StockAdjustmentListResponse(IReadOnlyList<StockAdjustmentResponse> Items);

/// <summary>A line of an adjustment; below zero for what is missing.</summary>
public sealed record StockAdjustmentLineResponse : ISiteScoped
{
    /// <summary>The store's site: masking reads it on each object, not on the adjustment around it.</summary>
    public required Guid? SiteId { get; init; }

    public required Guid ItemId { get; init; }

    public required string ItemCode { get; init; }

    /// <summary>What the store said it held of the item when this was submitted.</summary>
    public required decimal Held { get; init; }

    public required decimal Quantity { get; init; }

    public required string Unit { get; init; }

    [Sensitive(StockRules.CostField)]
    public decimal? Value { get; init; }

    public Guid? BinId { get; init; }

    public string? Lot { get; init; }

    public IReadOnlyList<string> Serials { get; init; } = [];
}

public sealed record StockAdjustmentResponse : ISiteScoped
{
    public required Guid? SiteId { get; init; }

    public required Guid Id { get; init; }

    public required string Status { get; init; }

    public required string Reason { get; init; }

    public required IReadOnlyList<StockAdjustmentLineResponse> Lines { get; init; }

    /// <summary>What it adds to the value of the store, or below zero takes from it.</summary>
    [Sensitive(StockRules.CostField)]
    public decimal? Total { get; init; }

    public required string Currency { get; init; }

    public required DateTimeOffset SubmittedAt { get; init; }

    public string? SubmittedBy { get; init; }

    public DateTimeOffset? DecidedAt { get; init; }

    public string? DecidedBy { get; init; }

    /// <summary>Why it was rejected.</summary>
    public string? RejectedFor { get; init; }

    public static StockAdjustmentResponse Of(StoreAdjustment stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var (adjustment, siteId) = stored;
        return new()
        {
            SiteId = siteId,
            Id = adjustment.Id.Value,
            Status = adjustment.Status.ToString().ToLowerInvariant(),
            Reason = adjustment.Reason,
            Lines = [.. adjustment.Lines.Select(line => new StockAdjustmentLineResponse
            {
                SiteId = siteId,
                ItemId = line.ItemId,
                ItemCode = line.ItemCode,
                Held = line.Held,
                Quantity = line.Sign * line.Quantity,
                Unit = line.Unit,
                Value = line.Sign * line.Value,
                BinId = line.BinId,
                Lot = line.Lot,
                Serials = line.Serials,
            })],
            Total = adjustment.Total,
            Currency = adjustment.Currency,
            SubmittedAt = adjustment.SubmittedAt,
            SubmittedBy = adjustment.SubmittedBy,
            DecidedAt = adjustment.DecidedAt,
            DecidedBy = adjustment.DecidedBy,
            RejectedFor = adjustment.RejectedFor,
        };
    }
}
