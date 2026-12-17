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

    private const string Keepers = One + "/keepers";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        MapReads(endpoints);
        MapWrites(endpoints);
        MapKeepers(endpoints);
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

    private static void MapKeepers(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Keepers, ListKeepersAsync)
            .RequirePermission(InventoryPermissions.StoresRead)
            .RequiresFeature(Features.Inventory)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListWarehouseKeepers");

        Managed(endpoints.MapGet(One + "/keeper-candidates", ListCandidatesAsync), "ListWarehouseKeeperCandidates")
            .ProducesProblem(StatusCodes.Status404NotFound);

        Managed(endpoints.MapPost(Keepers, AssignKeeperAsync), "AssignWarehouseKeeper")
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        Managed(endpoints.MapPost(Keepers + "/{dutyId:guid}/end", EndKeeperAsync), "EndWarehouseKeeper")
            .ProducesProblem(StatusCodes.Status400BadRequest)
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

    private static async Task<Results<Ok<KeeperListResponse>, ProblemHttpResult>> ListKeepersAsync(
        Guid warehouseId, [FromServices] KeeperRegister register, CancellationToken cancellationToken)
    {
        var result = await register.ListAsync(new WarehouseId(warehouseId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Ok(new KeeperListResponse([.. result.Value.Select(KeeperResponse.Of)]))
            : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<KeeperCandidateListResponse>, ProblemHttpResult>> ListCandidatesAsync(
        Guid warehouseId, [FromServices] KeeperRegister register, CancellationToken cancellationToken)
    {
        var result = await register.CandidatesAsync(new WarehouseId(warehouseId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new KeeperCandidateListResponse(result.Value)) : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<KeeperResponse>, ProblemHttpResult>> AssignKeeperAsync(
        Guid warehouseId, KeeperRequest request, [FromServices] KeeperRegister register, CancellationToken cancellationToken) =>
        Answer(await register.AssignAsync(new WarehouseId(warehouseId), request, cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Ok<KeeperResponse>, ProblemHttpResult>> EndKeeperAsync(
        [AsParameters] KeeperRoute duty, DutyEndRequest request, [FromServices] KeeperRegister register, CancellationToken cancellationToken) =>
        Answer(await register.EndAsync(new WarehouseId(duty.WarehouseId), duty.DutyId, request.LastDay, cancellationToken).ConfigureAwait(false));

    private static Results<Ok<KeeperResponse>, ProblemHttpResult> Answer(Result<NamedKeeper> result) =>
        result.IsSuccess ? TypedResults.Ok(KeeperResponse.Of(result.Value)) : result.Error.ToProblem();
}

/// <summary>Which duty of which store.</summary>
internal sealed record KeeperRoute([FromRoute] Guid WarehouseId, [FromRoute] Guid DutyId);

/// <summary>The last day of a duty.</summary>
public sealed record DutyEndRequest(DateOnly LastDay);

public sealed record KeeperListResponse(IReadOnlyList<KeeperResponse> Items);

public sealed record KeeperCandidateListResponse(IReadOnlyList<KeeperCandidate> Items);

public sealed record KeeperResponse
{
    public required Guid Id { get; init; }

    public required Guid UserId { get; init; }

    public required string Name { get; init; }

    public required DateOnly From { get; init; }

    public DateOnly? To { get; init; }

    public static KeeperResponse Of(NamedKeeper named)
    {
        ArgumentNullException.ThrowIfNull(named);
        return new()
        {
            Id = named.Keeper.Id,
            UserId = named.Keeper.UserId,
            Name = named.Name,
            From = named.Keeper.FromDay,
            To = named.Keeper.ToDay,
        };
    }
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
