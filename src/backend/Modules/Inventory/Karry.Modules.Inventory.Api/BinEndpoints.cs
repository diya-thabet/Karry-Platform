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

/// <summary>The bins of a store, over HTTP (US-P5-INV-01 AC3).</summary>
internal static class BinEndpoints
{
    private const string Bins = "/warehouses/{warehouseId:guid}/bins";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Bins, ListAsync)
            .RequirePermission(InventoryPermissions.StoresRead)
            .RequiresFeature(Features.Inventory)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListBins");
        Writing(endpoints.MapPost(Bins, AddAsync), "AddBin");
        Writing(endpoints.MapPost(Bins + "/{binId:guid}/archive", ArchiveAsync), "ArchiveBin");
    }

    private static RouteHandlerBuilder Writing(RouteHandlerBuilder endpoint, string name) => endpoint
        .RequirePermission(InventoryPermissions.StoresManage)
        .RequiresFeature(Features.Inventory)
        .RequireIdempotencyKey()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .WithName(name);

    private static async Task<Results<Ok<BinListResponse>, ProblemHttpResult>> ListAsync(
        Guid warehouseId, [FromServices] BinRegister bins, CancellationToken cancellationToken)
    {
        var result = await bins.ListAsync(new WarehouseId(warehouseId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new BinListResponse([.. result.Value.Select(BinResponse.Of)])) : result.Error.ToProblem();
    }

    private static async Task<Results<Created<BinResponse>, ProblemHttpResult>> AddAsync(
        Guid warehouseId, BinSheet request, [FromServices] BinRegister bins, CancellationToken cancellationToken)
    {
        var result = await bins.AddAsync(new WarehouseId(warehouseId), request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/inventory/warehouses/{warehouseId}/bins/{result.Value.Id}", BinResponse.Of(result.Value))
            : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<BinResponse>, ProblemHttpResult>> ArchiveAsync(
        [AsParameters] BinRoute route, [FromServices] BinRegister bins, CancellationToken cancellationToken)
    {
        var result = await bins.ArchiveAsync(route.Store, route.Bin, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(BinResponse.Of(result.Value)) : result.Error.ToProblem();
    }
}

/// <summary>The store and the bin a route names.</summary>
internal sealed record BinRoute(Guid WarehouseId, Guid BinId)
{
    public WarehouseId Store => new(WarehouseId);

    public BinId Bin => new(BinId);
}

public sealed record BinListResponse(IReadOnlyList<BinResponse> Items);

public sealed record BinResponse
{
    public required Guid Id { get; init; }

    public required string Code { get; init; }

    public string? Name { get; init; }

    public required string Status { get; init; }

    public static BinResponse Of(Bin bin)
    {
        ArgumentNullException.ThrowIfNull(bin);
        return new() { Id = bin.Id.Value, Code = bin.Code, Name = bin.Name, Status = bin.Status.ToString().ToLowerInvariant() };
    }
}
