using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Inventory.Api;

/// <summary>The company's stores over HTTP (US-P5-INV-01).</summary>
internal static class WarehouseEndpoints
{
    private const string Route = "/warehouses";

    private const string One = Route + "/{warehouseId:guid}";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        MapReads(endpoints);
        MapWrites(endpoints);
    }

    private static void MapReads(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Route, ListAsync)
            .RequirePermission(InventoryPermissions.StoresRead)
            .RequiresFeature(Features.Inventory)
            .WithName("ListWarehouses");

        endpoints.MapGet(One, GetAsync)
            .RequirePermission(InventoryPermissions.StoresRead)
            .RequiresFeature(Features.Inventory)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetWarehouse");
    }

    private static void MapWrites(IEndpointRouteBuilder endpoints)
    {
        Managed(endpoints.MapPost(Route, CreateAsync), "CreateWarehouse")
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest);

        Managed(endpoints.MapPut(One, ChangeAsync), "ChangeWarehouse")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        Managed(endpoints.MapPost(One + "/archive", ArchiveAsync), "ArchiveWarehouse")
            .ProducesProblem(StatusCodes.Status404NotFound);

        Managed(endpoints.MapPost(One + "/restore", RestoreAsync), "RestoreWarehouse")
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>What every change of a store asks and may answer.</summary>
    private static RouteHandlerBuilder Managed(RouteHandlerBuilder endpoint, string name) => endpoint
        .RequirePermission(InventoryPermissions.StoresManage)
        .RequiresFeature(Features.Inventory)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .WithName(name);

    private static async Task<Ok<WarehouseListResponse>> ListAsync(
        [FromServices] WarehouseRegister register, CancellationToken cancellationToken, bool includeArchived = false)
    {
        var stores = await register.ListAsync(includeArchived, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new WarehouseListResponse([.. stores.Select(WarehouseResponse.From)]));
    }

    private static async Task<Results<Ok<WarehouseResponse>, ProblemHttpResult>> GetAsync([AsParameters] WarehouseCall call) =>
        call.Answer(await call.Register.GetAsync(call.Id, call.Aborted).ConfigureAwait(false));

    private static async Task<Results<Created<WarehouseResponse>, ProblemHttpResult>> CreateAsync(
        NewWarehouse request, [FromServices] WarehouseRegister register, CancellationToken cancellationToken)
    {
        var result = await register.CreateAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/inventory/warehouses/{result.Value.Id}", WarehouseResponse.From(result.Value))
            : result.Error.ToProblem();
    }

    /// <summary><c>If-Match</c>: the <c>version</c> the form was filled from; a newer store is a 409.</summary>
    private static async Task<Results<Ok<WarehouseResponse>, ProblemHttpResult>> ChangeAsync(
        WarehouseChange request, [FromHeader(Name = "If-Match")] string? ifMatch, [AsParameters] WarehouseCall call)
    {
        var expected = RecordVersionHttp.Expected(ifMatch);
        return expected.IsSuccess
            ? call.Answer(await call.Register.ChangeAsync(call.Id, request, expected.Value, call.Aborted).ConfigureAwait(false))
            : expected.Error.ToProblem();
    }

    private static async Task<Results<Ok<WarehouseResponse>, ProblemHttpResult>> ArchiveAsync([AsParameters] WarehouseCall call) =>
        call.Answer(await call.Register.ArchiveAsync(call.Id, call.Aborted).ConfigureAwait(false));

    private static async Task<Results<Ok<WarehouseResponse>, ProblemHttpResult>> RestoreAsync([AsParameters] WarehouseCall call) =>
        call.Answer(await call.Register.RestoreAsync(call.Id, call.Aborted).ConfigureAwait(false));
}

/// <summary>A call about one store.</summary>
internal sealed class WarehouseCall
{
    [FromRoute]
    public Guid WarehouseId { get; set; }

    [FromServices]
    public WarehouseRegister Register { get; set; } = null!;

    public HttpContext Context { get; set; } = null!;

    public WarehouseId Id => new(WarehouseId);

    public CancellationToken Aborted => Context.RequestAborted;

    /// <summary>The store with its <c>ETag</c>, or why not.</summary>
    public Results<Ok<WarehouseResponse>, ProblemHttpResult> Answer(Result<Warehouse> result)
    {
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        Context.Response.SetETag(result.Value.Version);
        return TypedResults.Ok(WarehouseResponse.From(result.Value));
    }
}

public sealed record WarehouseListResponse(IReadOnlyList<WarehouseResponse> Items);

public sealed record WarehouseResponse
{
    public required Guid Id { get; init; }

    public required Guid SiteId { get; init; }

    public required string Name { get; init; }

    public required string Kind { get; init; }

    public required string Status { get; init; }

    public required DateTimeOffset ChangedAt { get; init; }

    public required string Version { get; init; }

    public static WarehouseResponse From(Warehouse store)
    {
        ArgumentNullException.ThrowIfNull(store);
        return new()
        {
            Id = store.Id.Value,
            SiteId = store.SiteId,
            Name = store.Name,
            Kind = WarehouseKinds.Code(store.Kind),
            Status = store.Status == WarehouseStatus.Active ? "active" : "archived",
            ChangedAt = store.ChangedAt,
            Version = RecordVersionHttp.ETag(store.Version),
        };
    }
}
