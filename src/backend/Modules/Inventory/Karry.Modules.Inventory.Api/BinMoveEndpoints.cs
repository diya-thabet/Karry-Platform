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

/// <summary>Stock moved between the bins of a store, or put in one for the first time, over HTTP (C-50).</summary>
internal static class BinMoveEndpoints
{
    private const string Moves = "/warehouses/{warehouseId:guid}/bin-moves";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Moves, ListAsync)
            .RequirePermission(InventoryPermissions.StockRead)
            .RequiresFeature(Features.Inventory)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListBinMoves");
        endpoints.MapPost(Moves, MoveAsync)
            .RequirePermission(InventoryPermissions.StockAdjust)
            .RequiresFeature(Features.Inventory)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("MoveBetweenBins");
    }

    private static async Task<Results<Ok<BinMoveListResponse>, ProblemHttpResult>> ListAsync(
        Guid warehouseId, [FromServices] BinMoving moving, CancellationToken cancellationToken)
    {
        var result = await moving.ListAsync(new WarehouseId(warehouseId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new BinMoveListResponse([.. result.Value.Select(BinMoveResponse.Of)])) : result.Error.ToProblem();
    }

    private static async Task<Results<Created<BinMoveResponse>, ProblemHttpResult>> MoveAsync(
        Guid warehouseId, BinMoveRequest request, [FromServices] BinMoving moving, CancellationToken cancellationToken)
    {
        var result = await moving.MoveAsync(new WarehouseId(warehouseId), request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/inventory/warehouses/{warehouseId}/bin-moves", BinMoveResponse.Of(result.Value))
            : result.Error.ToProblem();
    }
}

public sealed record BinMoveListResponse(IReadOnlyList<BinMoveResponse> Items);

/// <summary>What was put where, by whom.</summary>
public sealed record BinMoveResponse
{
    public required Guid Id { get; init; }

    public required IReadOnlyList<BinMoveLine> Lines { get; init; }

    public required DateTimeOffset MovedAt { get; init; }

    public string? MovedBy { get; init; }

    public static BinMoveResponse Of(BinMove move)
    {
        ArgumentNullException.ThrowIfNull(move);
        return new() { Id = move.Id.Value, Lines = move.Lines, MovedAt = move.MovedAt, MovedBy = move.MovedBy };
    }
}
