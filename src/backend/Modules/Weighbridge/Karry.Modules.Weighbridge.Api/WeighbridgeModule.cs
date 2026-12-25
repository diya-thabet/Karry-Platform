using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Modules;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;
using Karry.Modules.Weighbridge.Infrastructure;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Weighbridge.Api;

/// <summary>
/// The weighbridge (ADR-0042): haulers and trucks in P3.2 (US-P3-SAL-04); tickets, numbering and the desk follow. Routes
/// under <c>/api/v1/weighbridge</c>.
/// </summary>
public sealed class WeighbridgeModule : IModule
{
    public string Name => "weighbridge";

    public IReadOnlyList<PermissionDefinition> Permissions => WeighbridgePermissions.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var connectionString = configuration.GetConnectionString("Karry");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            // Host without a database (some host tests): endpoints still map ([FromServices]) and fail only when called.
            return;
        }

        services.AddWeighbridgeInfrastructure(connectionString);
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/haulers", ListHaulersAsync).RequirePermission(WeighbridgePermissions.TrucksRead).WithName("ListHaulers");

        endpoints.MapPost("/haulers", CreateHaulerAsync)
            .RequirePermission(WeighbridgePermissions.TrucksManage)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("CreateHauler");

        endpoints.MapPut("/haulers/{haulerId:guid}", ChangeHaulerAsync)
            .RequirePermission(WeighbridgePermissions.TrucksManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ChangeHauler");

        // The desk's search: any part of the plate, spaces, dashes and case ignored (TC-P3-WB-016).
        endpoints.MapGet("/trucks", SearchTrucksAsync)
            .RequirePermission(WeighbridgePermissions.TrucksRead)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("SearchTrucks");

        endpoints.MapGet("/trucks/{truckId:guid}", GetTruckAsync)
            .RequirePermission(WeighbridgePermissions.TrucksRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetTruck");

        endpoints.MapPost("/trucks", RegisterTruckAsync)
            .RequirePermission(WeighbridgePermissions.TrucksManage)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RegisterTruck");

        // US-P3-SAL-04 AC2: a plate nobody knew, so the truck can be weighed; unverified and flagged (RULE-WB-09).
        endpoints.MapPost("/trucks/unknown", CreateUnknownTruckAsync)
            .RequirePermission(WeighbridgePermissions.TrucksManage)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("CreateUnknownTruck");

        endpoints.MapPut("/trucks/{truckId:guid}", ChangeTruckAsync)
            .RequirePermission(WeighbridgePermissions.TrucksManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ChangeTruck");

        endpoints.MapPost("/trucks/{truckId:guid}/verify", VerifyTruckAsync)
            .RequirePermission(WeighbridgePermissions.TrucksVerify)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("VerifyTruck");

        endpoints.MapPost("/trucks/{truckId:guid}/archive", ArchiveTruckAsync)
            .RequirePermission(WeighbridgePermissions.TrucksManage)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ArchiveTruck");

        endpoints.MapPost("/trucks/{truckId:guid}/restore", RestoreTruckAsync)
            .RequirePermission(WeighbridgePermissions.TrucksManage)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RestoreTruck");

        // Ticket numbering (P3.3, ADR-0043) and scale tickets (P3.4, ADR-0044).
        NumberingEndpoints.Map(endpoints);
        TicketEndpoints.Map(endpoints);
        ReversalEndpoints.Map(endpoints);
        DailyCloseEndpoints.Map(endpoints);
    }

    private static async Task<Ok<HaulerListResponse>> ListHaulersAsync(
        [FromServices] HaulerOperations haulers, CancellationToken cancellationToken, bool includeArchived = false) =>
        TypedResults.Ok(new HaulerListResponse([.. (await haulers.ListAsync(includeArchived, cancellationToken).ConfigureAwait(false)).Select(HaulerResponse.From)]));

    private static async Task<Results<Created<HaulerResponse>, ProblemHttpResult>> CreateHaulerAsync(
        HaulerInput request, [FromServices] HaulerOperations haulers, CancellationToken cancellationToken)
    {
        var result = await haulers.CreateAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/weighbridge/haulers/{result.Value.Id}", HaulerResponse.From(result.Value))
            : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<HaulerResponse>, ProblemHttpResult>> ChangeHaulerAsync(
        [FromRoute(Name = "haulerId")] Guid haulerId, HaulerInput request, [FromHeader(Name = "If-Match")] string? ifMatch, [AsParameters] HaulerCall call)
    {
        var expected = RecordVersionHttp.Expected(ifMatch);
        if (!expected.IsSuccess)
        {
            return expected.Error.ToProblem();
        }

        var result = await call.Haulers.ChangeAsync(new HaulerId(haulerId), request, call.CancellationToken, expected.Value).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        call.Response.SetETag(result.Value.Version);
        return TypedResults.Ok(HaulerResponse.From(result.Value));
    }

    /// <summary><c>plate</c>: any part of it; <c>status</c>: active, unverified or archived; at most 50, exact plate first.</summary>
    private static async Task<Results<Ok<TruckListResponse>, ProblemHttpResult>> SearchTrucksAsync(
        [FromServices] TruckOperations trucks, [AsParameters] TruckSearchQuery query, CancellationToken cancellationToken)
    {
        var found = await trucks.SearchAsync(new TruckSearchInput(query.Plate, query.Status, query.HaulerId), cancellationToken).ConfigureAwait(false);
        return found.IsSuccess ? TypedResults.Ok(new TruckListResponse([.. found.Value.Select(TruckResponse.From)])) : found.Error.ToProblem();
    }

    private static async Task<Results<Ok<TruckResponse>, ProblemHttpResult>> GetTruckAsync([AsParameters] TruckCall call) =>
        Respond(await call.Trucks.GetAsync(call.Id(), call.CancellationToken).ConfigureAwait(false), call.Response);

    private static async Task<Results<Created<TruckResponse>, ProblemHttpResult>> RegisterTruckAsync(
        TruckInput request, [FromServices] TruckOperations trucks, CancellationToken cancellationToken) =>
        Created(await trucks.RegisterAsync(request, cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Created<TruckResponse>, ProblemHttpResult>> CreateUnknownTruckAsync(
        UnknownTruckInput request, [FromServices] TruckOperations trucks, CancellationToken cancellationToken) =>
        Created(await trucks.CreateUnknownAsync(request, cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Ok<TruckResponse>, ProblemHttpResult>> ChangeTruckAsync(
        [AsParameters] TruckCall call, TruckInput request, [FromHeader(Name = "If-Match")] string? ifMatch)
    {
        var expected = RecordVersionHttp.Expected(ifMatch);
        return expected.IsSuccess
            ? Respond(await call.Trucks.ChangeAsync(call.Id(), request, call.CancellationToken, expected.Value).ConfigureAwait(false), call.Response)
            : expected.Error.ToProblem();
    }

    private static async Task<Results<Ok<TruckResponse>, ProblemHttpResult>> VerifyTruckAsync([AsParameters] TruckCall call) =>
        Respond(await call.Trucks.VerifyAsync(call.Id(), call.CancellationToken).ConfigureAwait(false), call.Response);

    private static async Task<Results<Ok<TruckResponse>, ProblemHttpResult>> ArchiveTruckAsync([AsParameters] TruckCall call) =>
        Respond(await call.Trucks.ArchiveAsync(call.Id(), call.CancellationToken).ConfigureAwait(false), call.Response);

    private static async Task<Results<Ok<TruckResponse>, ProblemHttpResult>> RestoreTruckAsync([AsParameters] TruckCall call) =>
        Respond(await call.Trucks.RestoreAsync(call.Id(), call.CancellationToken).ConfigureAwait(false), call.Response);

    private static Results<Created<TruckResponse>, ProblemHttpResult> Created(Result<Truck> result) =>
        result.IsSuccess
            ? TypedResults.Created($"/api/v1/weighbridge/trucks/{result.Value.Id}", TruckResponse.From(result.Value))
            : result.Error.ToProblem();

    private static Results<Ok<TruckResponse>, ProblemHttpResult> Respond(Result<Truck> result, HttpResponse response)
    {
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        response.SetETag(result.Value.Version);
        return TypedResults.Ok(TruckResponse.From(result.Value));
    }
}

/// <summary>What the host gives a handler of one hauler: the operations, the response (its <c>ETag</c>), the cancellation.</summary>
internal readonly record struct HaulerCall([property: FromServices] HaulerOperations Haulers, HttpResponse Response, CancellationToken CancellationToken);

/// <summary>What every call on one truck needs: the truck addressed, the response (its <c>ETag</c>), the operations.</summary>
internal sealed class TruckCall
{
    [FromRoute(Name = "truckId")]
    public Guid TruckId { get; init; }

    public HttpResponse Response { get; init; } = null!;

    [FromServices]
    public TruckOperations Trucks { get; init; } = null!;

    public CancellationToken CancellationToken { get; init; }

    public TruckId Id() => new(TruckId);
}

/// <summary>The search, as the query string names it (all optional).</summary>
internal readonly record struct TruckSearchQuery(
    [property: FromQuery(Name = "plate")] string? Plate,
    [property: FromQuery(Name = "status")] string? Status,
    [property: FromQuery(Name = "haulerId")] Guid? HaulerId);

public sealed record HaulerListResponse(IReadOnlyList<HaulerResponse> Items);

public sealed record HaulerResponse(Guid Id, string Name, string? Phone, string Status, DateTimeOffset CreatedAt, DateTimeOffset ChangedAt, string Version)
{
    public static HaulerResponse From(Hauler hauler)
    {
        ArgumentNullException.ThrowIfNull(hauler);
        return new(hauler.Id.Value, hauler.Name, hauler.Phone, hauler.Status.ToString().ToLowerInvariant(), hauler.CreatedAt, hauler.ChangedAt,
            RecordVersionHttp.ETag(hauler.Version));
    }
}

public sealed record TruckListResponse(IReadOnlyList<TruckResponse> Items);

/// <summary>A registered tare: <c>Kg</c> (whole kg), the day it was established and <c>Method</c> (weighed or declared).</summary>
public sealed record TareResponse(decimal Kg, DateOnly On, string Method);

/// <summary>
/// A truck. <c>Plate</c> as written; <c>PlateKey</c> what plates are compared on. <c>Status</c>: active, unverified
/// (created at the desk, flagged until verified) or archived. Masses in kg.
/// </summary>
public sealed record TruckResponse(
    Guid Id, string Plate, string PlateKey, Guid? HaulerId, TareResponse? Tare, decimal? MaxPayloadKg, string? Axles, string Status,
    DateTimeOffset CreatedAt, DateTimeOffset ChangedAt, string Version)
{
    public static TruckResponse From(Truck truck)
    {
        ArgumentNullException.ThrowIfNull(truck);
        return new(truck.Id.Value, truck.Plate, truck.PlateKey, truck.HaulerId,
            truck.Tare is { } tare ? new TareResponse(tare.Kg, tare.On, TruckRules.MethodCode(tare.Method)) : null,
            truck.MaxPayloadKg, truck.Axles, truck.Status.ToString().ToLowerInvariant(), truck.CreatedAt, truck.ChangedAt, RecordVersionHttp.ETag(truck.Version));
    }
}
