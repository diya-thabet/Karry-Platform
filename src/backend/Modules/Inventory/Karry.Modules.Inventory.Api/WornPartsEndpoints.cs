using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Entitlements;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Inventory.Api;

/// <summary>Worn parts put in a quarantine store, over HTTP (US-P5-INV-06).</summary>
internal static class WornPartsEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/warehouses/{warehouseId:guid}/worn-parts", ListAsync)
            .RequirePermission(InventoryPermissions.StockRead)
            .RequiresFeature(Features.Inventory)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListWornParts");
        endpoints.MapPost("/warehouses/{warehouseId:guid}/worn-parts", TakeAsync)
            .RequirePermission(InventoryPermissions.StockIssue)
            .RequiresFeature(Features.Inventory)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("TakeWornParts");
    }

    private static async Task<Results<Ok<WornPartsListResponse>, ProblemHttpResult>> ListAsync(
        Guid warehouseId, [FromServices] WornPartsTaking taking, CancellationToken cancellationToken)
    {
        var result = await taking.ListAsync(new WarehouseId(warehouseId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new WornPartsListResponse([.. result.Value.Select(WornPartsResponse.Of)])) : result.Error.ToProblem();
    }

    private static async Task<Results<Created<WornPartsResponse>, ProblemHttpResult>> TakeAsync(
        Guid warehouseId, WornPartsRequest request, [FromServices] WornPartsTaking taking, CancellationToken cancellationToken)
    {
        var result = await taking.TakeAsync(new WarehouseId(warehouseId), request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/inventory/warehouses/{warehouseId}/worn-parts", WornPartsResponse.Of(result.Value))
            : result.Error.ToProblem();
    }
}

public sealed record WornPartsListResponse(IReadOnlyList<WornPartsResponse> Items);

/// <summary>Worn parts as they were taken in; they are worth nothing.</summary>
public sealed record WornPartsResponse
{
    public required Guid SiteId { get; init; }

    public required Guid Id { get; init; }

    public Guid? WorkOrderId { get; init; }

    public required Guid AssetId { get; init; }

    public string? Note { get; init; }

    public required IReadOnlyList<WornLine> Lines { get; init; }

    public required DateTimeOffset TakenAt { get; init; }

    public string? TakenBy { get; init; }

    public static WornPartsResponse Of(StoreWornParts stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var (worn, siteId) = stored;
        return new()
        {
            SiteId = siteId,
            Id = worn.Id.Value,
            WorkOrderId = worn.WorkOrderId,
            AssetId = worn.AssetId,
            Note = worn.Note,
            Lines = worn.Lines,
            TakenAt = worn.TakenAt,
            TakenBy = worn.TakenBy,
        };
    }
}
