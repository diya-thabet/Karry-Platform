using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Modules;
using Karry.Modules.Fuel.Application;
using Karry.Modules.Fuel.Domain;
using Karry.Modules.Fuel.Infrastructure;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Fuel.Api;

/// <summary>The company's fuel storages (US-P3-FUEL-01, ADR-0046). Routes under <c>/api/v1/fuel</c>.</summary>
public sealed class FuelModule : IModule
{
    public string Name => "fuel";

    public IReadOnlyList<PermissionDefinition> Permissions => FuelPermissions.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var connectionString = configuration.GetConnectionString("Karry");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            // Host without a database (some host tests): endpoints still map ([FromServices]) and fail only when called.
            return;
        }

        services.AddFuelInfrastructure(connectionString);
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/storages", ListAsync)
            .RequirePermission(FuelPermissions.StoragesRead)
            .WithName("ListFuelStorages");

        endpoints.MapGet("/storages/{storageId:guid}", GetAsync)
            .RequirePermission(FuelPermissions.StoragesRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetFuelStorage");

        endpoints.MapPost("/storages", RegisterAsync)
            .RequirePermission(FuelPermissions.StoragesManage)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RegisterFuelStorage");

        endpoints.MapPut("/storages/{storageId:guid}", ChangeAsync)
            .RequirePermission(FuelPermissions.StoragesManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ChangeFuelStorage");

        endpoints.MapPost("/storages/{storageId:guid}/archive", ArchiveAsync)
            .RequirePermission(FuelPermissions.StoragesManage)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ArchiveFuelStorage");

        endpoints.MapPost("/storages/{storageId:guid}/restore", RestoreAsync)
            .RequirePermission(FuelPermissions.StoragesManage)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RestoreFuelStorage");

        CalibrationEndpoints.Map(endpoints);
        OpeningStockEndpoints.Map(endpoints);
        DipEndpoints.Map(endpoints);
        DeliveryEndpoints.Map(endpoints);
        DispenseEndpoints.Map(endpoints);
        OtherUseEndpoints.Map(endpoints);
        ReconciliationEndpoints.Map(endpoints);
        ConsumptionEndpoints.Map(endpoints);
        FuelPriceEndpoints.Map(endpoints);
    }

    private static async Task<Ok<StorageListResponse>> ListAsync(
        [FromServices] StorageOperations storages, CancellationToken cancellationToken, Guid? siteId = null, bool includeArchived = false)
    {
        var list = await storages.ListAsync(siteId, includeArchived, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new StorageListResponse([.. list.Select(StorageResponse.From)]));
    }

    private static async Task<Results<Ok<StorageResponse>, ProblemHttpResult>> GetAsync(
        Guid storageId, HttpResponse response, [FromServices] StorageOperations storages, CancellationToken cancellationToken) =>
        Respond(await storages.GetAsync(new StorageId(storageId), cancellationToken).ConfigureAwait(false), response);

    private static async Task<Results<Created<StorageResponse>, ProblemHttpResult>> RegisterAsync(
        StorageInput request, [FromServices] StorageOperations storages, CancellationToken cancellationToken)
    {
        var result = await storages.RegisterAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/fuel/storages/{result.Value.Id}", StorageResponse.From(result.Value))
            : result.Error.ToProblem();
    }

    /// <summary><c>If-Match</c>: the version the form was filled from; a newer storage is a 409.</summary>
    private static async Task<Results<Ok<StorageResponse>, ProblemHttpResult>> ChangeAsync(
        StorageInput request, [FromHeader(Name = "If-Match")] string? ifMatch, [AsParameters] StorageCall call)
    {
        var expected = RecordVersionHttp.Expected(ifMatch);
        return expected.IsSuccess
            ? Respond(await call.Storages.ChangeAsync(call.Id, request, expected.Value, call.Aborted).ConfigureAwait(false), call.Response)
            : expected.Error.ToProblem();
    }

    private static async Task<Results<Ok<StorageResponse>, ProblemHttpResult>> ArchiveAsync([AsParameters] StorageCall call) =>
        Respond(await call.Storages.SetStatusAsync(call.Id, StorageStatus.Archived, call.Aborted).ConfigureAwait(false), call.Response);

    private static async Task<Results<Ok<StorageResponse>, ProblemHttpResult>> RestoreAsync([AsParameters] StorageCall call) =>
        Respond(await call.Storages.SetStatusAsync(call.Id, StorageStatus.Active, call.Aborted).ConfigureAwait(false), call.Response);

    private static Results<Ok<StorageResponse>, ProblemHttpResult> Respond(Result<FuelStorage> result, HttpResponse response)
    {
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        response.SetETag(result.Value.Version);
        return TypedResults.Ok(StorageResponse.From(result.Value));
    }
}

/// <summary>A call about one storage: its route value and what answers it.</summary>
internal sealed class StorageCall
{
    [FromRoute]
    public Guid StorageId { get; set; }

    [FromServices]
    public StorageOperations Storages { get; set; } = null!;

    public HttpContext Context { get; set; } = null!;

    public StorageId Id => new(StorageId);

    public HttpResponse Response => Context.Response;

    public CancellationToken Aborted => Context.RequestAborted;
}

public sealed record StorageListResponse(IReadOnlyList<StorageResponse> Items);

/// <summary>A tank or bowser; the capacity is in litres.</summary>
public sealed record StorageResponse
{
    public required Guid Id { get; init; }

    public required Guid SiteId { get; init; }

    public required string Code { get; init; }

    public required string Kind { get; init; }

    public required string Product { get; init; }

    public required string Name { get; init; }

    public required decimal CapacityLitres { get; init; }

    public string? MeterSerial { get; init; }

    public required string Status { get; init; }

    public required string Version { get; init; }

    public static StorageResponse From(FuelStorage storage)
    {
        ArgumentNullException.ThrowIfNull(storage);
        return new()
        {
            Id = storage.Id.Value,
            SiteId = storage.SiteId,
            Code = storage.Code,
            Kind = Lower(storage.Kind),
            Product = Lower(storage.Product),
            Name = storage.Name,
            CapacityLitres = storage.CapacityLitres,
            MeterSerial = storage.MeterSerial,
            Status = Lower(storage.Status),
            Version = RecordVersionHttp.ETag(storage.Version),
        };
    }

    private static string Lower(Enum value) => value.ToString().ToLowerInvariant();
}
