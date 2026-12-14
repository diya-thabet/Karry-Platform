using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Maintenance.Api;

/// <summary>The catalogue of parts over HTTP (US-P4-MNT-01).</summary>
internal static class ComponentEndpoints
{
    private const string Route = "/component-types";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        MapReads(endpoints);
        MapWrites(endpoints);
    }

    private static void MapReads(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Route, ListAsync)
            .RequirePermission(MaintenancePermissions.CatalogRead)
            .RequiresFeature(Features.Maintenance)
            .WithName("ListComponentTypes");

        endpoints.MapGet(Route + "/{componentTypeId:guid}", GetAsync)
            .RequirePermission(MaintenancePermissions.CatalogRead)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetComponentType");
    }

    private static void MapWrites(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(Route, CreateAsync)
            .RequirePermission(MaintenancePermissions.CatalogManage)
            .RequiresFeature(Features.Maintenance)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("CreateComponentType");

        endpoints.MapPut(Route + "/{componentTypeId:guid}", ChangeAsync)
            .RequirePermission(MaintenancePermissions.CatalogManage)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ChangeComponentType");

        endpoints.MapPost(Route + "/{componentTypeId:guid}/archive", ArchiveAsync)
            .RequirePermission(MaintenancePermissions.CatalogManage)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ArchiveComponentType");

        endpoints.MapPost(Route + "/{componentTypeId:guid}/restore", RestoreAsync)
            .RequirePermission(MaintenancePermissions.CatalogManage)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RestoreComponentType");
    }

    private static async Task<Ok<ComponentTypeListResponse>> ListAsync(
        [FromServices] ComponentCatalog catalog, CancellationToken cancellationToken, bool includeArchived = false)
    {
        var parts = await catalog.ListAsync(includeArchived, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new ComponentTypeListResponse([.. parts.Select(ComponentTypeResponse.From)]));
    }

    private static async Task<Results<Ok<ComponentTypeResponse>, ProblemHttpResult>> GetAsync([AsParameters] ComponentCall call) =>
        call.Answer(await call.Catalog.GetAsync(call.Id, call.Aborted).ConfigureAwait(false));

    private static async Task<Results<Created<ComponentTypeResponse>, ProblemHttpResult>> CreateAsync(
        ComponentInput request, [FromServices] ComponentCatalog catalog, CancellationToken cancellationToken)
    {
        var result = await catalog.CreateAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/maintenance/component-types/{result.Value.Id}", ComponentTypeResponse.From(result.Value))
            : result.Error.ToProblem();
    }

    /// <summary><c>If-Match</c>: the <c>ETag</c> (or <c>version</c>) the form was filled from; a newer part is a 409 (H-C1).</summary>
    private static async Task<Results<Ok<ComponentTypeResponse>, ProblemHttpResult>> ChangeAsync(
        ComponentInput request, [FromHeader(Name = "If-Match")] string? ifMatch, [AsParameters] ComponentCall call)
    {
        var expected = RecordVersionHttp.Expected(ifMatch);
        return expected.IsSuccess
            ? call.Answer(await call.Catalog.ChangeAsync(call.Id, request, expected.Value, call.Aborted).ConfigureAwait(false))
            : expected.Error.ToProblem();
    }

    private static async Task<Results<Ok<ComponentTypeResponse>, ProblemHttpResult>> ArchiveAsync([AsParameters] ComponentCall call) =>
        call.Answer(await call.Catalog.ArchiveAsync(call.Id, call.Aborted).ConfigureAwait(false));

    private static async Task<Results<Ok<ComponentTypeResponse>, ProblemHttpResult>> RestoreAsync([AsParameters] ComponentCall call) =>
        call.Answer(await call.Catalog.RestoreAsync(call.Id, call.Aborted).ConfigureAwait(false));
}

/// <summary>A call about one part.</summary>
internal sealed class ComponentCall
{
    [FromRoute]
    public Guid ComponentTypeId { get; set; }

    [FromServices]
    public ComponentCatalog Catalog { get; set; } = null!;

    public HttpContext Context { get; set; } = null!;

    public ComponentTypeId Id => new(ComponentTypeId);

    public CancellationToken Aborted => Context.RequestAborted;

    /// <summary>The part with its <c>ETag</c>, or why not.</summary>
    public Results<Ok<ComponentTypeResponse>, ProblemHttpResult> Answer(Result<ComponentType> result)
    {
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        Context.Response.SetETag(result.Value.Version);
        return TypedResults.Ok(ComponentTypeResponse.From(result.Value));
    }
}

public sealed record ComponentTypeListResponse(IReadOnlyList<ComponentTypeResponse> Items);

/// <summary>A part of the catalogue: its sheet, and its state.</summary>
public sealed record ComponentTypeResponse
{
    public required Guid Id { get; init; }

    public required ComponentSheet Sheet { get; init; }

    /// <summary>The library part it was taken from, if any.</summary>
    public string? LibraryKey { get; init; }

    public required string Status { get; init; }

    public required DateTimeOffset ChangedAt { get; init; }

    public DateTimeOffset? ArchivedAt { get; init; }

    public required string Version { get; init; }

    public static ComponentTypeResponse From(ComponentType part)
    {
        ArgumentNullException.ThrowIfNull(part);
        return new()
        {
            Id = part.Id.Value,
            Sheet = part.Sheet,
            LibraryKey = part.LibraryKey,
            Status = part.Status == ComponentStatus.Active ? "active" : "archived",
            ChangedAt = part.ChangedAt,
            ArchivedAt = part.ArchivedAt,
            Version = RecordVersionHttp.ETag(part.Version),
        };
    }
}
