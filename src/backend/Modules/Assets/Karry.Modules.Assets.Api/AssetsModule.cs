using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Modules;
using Karry.Modules.Assets.Application;
using Karry.Modules.Assets.Domain;
using Karry.Modules.Assets.Infrastructure;
using Karry.SharedKernel.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Assets.Api;

/// <summary>
/// The company's machines (US-P1-AST-01 … 03, ADR-0026): the type catalogue, the register with search, filters and moves
/// between sites, and the meters with their append-only readings. Routes under <c>/api/v1/assets</c>.
/// </summary>
public sealed class AssetsModule : IModule
{
    public string Name => "assets";

    public IReadOnlyList<PermissionDefinition> Permissions => AssetsPermissions.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var connectionString = configuration.GetConnectionString("Karry");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            // Host without a database (some host tests): endpoints still map ([FromServices]) and fail only when called.
            return;
        }

        services.AddAssetsInfrastructure(connectionString, configuration);
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        MapRegister(endpoints);
        MapPhotoAndLabels(endpoints);
        MapMeters(endpoints);
    }

    /// <summary>The type catalogue and the register: search, read, register, change, move, status.</summary>
    private static void MapRegister(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/types", ListAssetTypes)
            .RequirePermission(AssetsPermissions.RegistryRead)
            .WithName("ListAssetTypes");

        endpoints.MapGet("", SearchAssetsAsync)
            .RequirePermission(AssetsPermissions.RegistryRead)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("SearchAssets");

        endpoints.MapGet("/{assetId:guid}", GetAssetAsync)
            .RequirePermission(AssetsPermissions.RegistryRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetAsset");

        endpoints.MapPost("", RegisterAssetAsync)
            .RequirePermission(AssetsPermissions.RegistryManage)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RegisterAsset");

        endpoints.MapPut("/{assetId:guid}", ChangeAssetAsync)
            .RequirePermission(AssetsPermissions.RegistryManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ChangeAsset");

        // A new arrival in the asset's site history (append-only); the caller manages both sites.
        endpoints.MapPost("/{assetId:guid}/move", MoveAssetAsync)
            .RequirePermission(AssetsPermissions.RegistryManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("MoveAsset");

        endpoints.MapPut("/{assetId:guid}/fuel-tank", SetFuelTankAsync)
            .RequirePermission(AssetsPermissions.RegistryManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SetAssetFuelTank");

        endpoints.MapPost("/{assetId:guid}/status", SetAssetStatusAsync)
            .RequirePermission(AssetsPermissions.RegistryManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SetAssetStatus");
    }

    /// <summary>The photo and the QR labels.</summary>
    private static void MapPhotoAndLabels(IEndpointRouteBuilder endpoints)
    {
        // Photo (US-P1-AST-02 AC1): in object storage, streamed after the same checks as the asset.
        endpoints.MapPut("/{assetId:guid}/photo", SetPhotoAsync)
            .RequirePermission(AssetsPermissions.RegistryManage)
            .Accepts<IFormFile>("image/jpeg", "image/png", "image/webp")
            .WithMaxBody(2L * AssetPhotos.MaxBytes)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("SetAssetPhoto");

        endpoints.MapGet("/{assetId:guid}/photo", PhotoAsync)
            .RequirePermission(AssetsPermissions.RegistryRead)
            .Produces(StatusCodes.Status200OK, contentType: "image/jpeg")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetAssetPhoto");

        endpoints.MapDelete("/{assetId:guid}/photo", RemovePhotoAsync)
            .RequirePermission(AssetsPermissions.RegistryManage)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("RemoveAssetPhoto");

        // QR labels (US-P1-AST-02 AC2, ADR-0026): a scanned label resolves only inside the caller's company and sites.
        endpoints.MapGet("/labels/{label}", ResolveLabelAsync)
            .RequirePermission(AssetsPermissions.RegistryRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ResolveAssetLabel");

        endpoints.MapPost("/labels/sheet", LabelSheetAsync)
            .RequirePermission(AssetsPermissions.RegistryManage)
            .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("PrintAssetLabels");

        endpoints.MapPost("/{assetId:guid}/label", ReissueLabelAsync)
            .RequirePermission(AssetsPermissions.RegistryManage)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ReissueAssetLabel");
    }

    /// <summary>The meters, their readings, events and evidence.</summary>
    private static void MapMeters(IEndpointRouteBuilder endpoints)
    {
        // Meters (US-P1-AST-03): readings are only ever added (TC-P1-AST-002); there is no route to change or remove one.
        endpoints.MapGet("/{assetId:guid}/meters", ListMetersAsync)
            .RequirePermission(AssetsPermissions.RegistryRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListMeters");

        endpoints.MapPost("/{assetId:guid}/meters", AddMeterAsync)
            .RequirePermission(AssetsPermissions.RegistryManage)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("AddMeter");

        endpoints.MapPost("/{assetId:guid}/meters/{meterId:guid}/status", SetMeterStatusAsync)
            .RequirePermission(AssetsPermissions.RegistryManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("SetMeterStatus");

        endpoints.MapPost("/{assetId:guid}/meters/{meterId:guid}/readings", RecordReadingAsync)
            .RequirePermission(AssetsPermissions.RegistryManage)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RecordMeterReading");

        endpoints.MapGet("/{assetId:guid}/meters/{meterId:guid}/readings", ListReadingsAsync)
            .RequirePermission(AssetsPermissions.RegistryRead)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListMeterReadings");

        // Meter events (US-P2-AST-01, 02; ADR-0036 §5): replaced, reset, failed, repaired, with a reason and photos.
        endpoints.MapPost("/{assetId:guid}/meters/{meterId:guid}/events", RecordMeterEventAsync)
            .RequirePermission(AssetsPermissions.RegistryManage)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RecordMeterEvent");

        endpoints.MapPost("/{assetId:guid}/meters/{meterId:guid}/evidence", UploadMeterEvidenceAsync)
            .RequirePermission(AssetsPermissions.RegistryManage)
            .Accepts<IFormFile>("image/jpeg", "image/png", "image/webp")
            .WithMaxBody(2L * AssetPhotos.MaxBytes)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("UploadMeterEvidence");

        endpoints.MapGet("/{assetId:guid}/meters/{meterId:guid}/evidence/{sha256}", MeterEvidenceAsync)
            .RequirePermission(AssetsPermissions.RegistryRead)
            .Produces(StatusCodes.Status200OK, contentType: "image/jpeg")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetMeterEvidence");

        endpoints.MapGet("/{assetId:guid}/meters/{meterId:guid}/events", ListMeterEventsAsync)
            .RequirePermission(AssetsPermissions.RegistryRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListMeterEvents");
    }

    private static Ok<AssetTypeListResponse> ListAssetTypes() =>
        TypedResults.Ok(new AssetTypeListResponse([.. AssetTypes.All.Select(AssetTypeResponse.From)]));

    private static async Task<Results<Ok<AssetListResponse>, ProblemHttpResult>> SearchAssetsAsync(
        [FromServices] AssetOperations assets, [AsParameters] AssetSearchQuery query, CancellationToken cancellationToken)
    {
        var search = new AssetSearch(query.Q, query.SiteId, query.Type, query.Status, query.Cursor, query.Limit);
        var result = await assets.SearchAsync(search, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Ok(new AssetListResponse([.. result.Value.Items.Select(AssetResponse.From)], result.Value.NextCursor))
            : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<AssetResponse>, ProblemHttpResult>> GetAssetAsync(
        Guid assetId, HttpResponse response, [FromServices] AssetOperations assets, CancellationToken cancellationToken) =>
        Respond(await assets.GetAsync(new AssetId(assetId), cancellationToken).ConfigureAwait(false), response);

    private static async Task<Results<Created<AssetResponse>, ProblemHttpResult>> RegisterAssetAsync(
        AssetInput request, [FromServices] AssetOperations assets, CancellationToken cancellationToken)
    {
        var result = await assets.RegisterAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/assets/{result.Value.Id}", AssetResponse.From(result.Value))
            : result.Error.ToProblem();
    }

    /// <summary><c>If-Match</c>: the <c>ETag</c> (or <c>version</c>) the form was filled from; a newer asset is a 409 (H-C1).</summary>
    private static async Task<Results<Ok<AssetResponse>, ProblemHttpResult>> ChangeAssetAsync(
        Guid assetId, AssetChangeInput request, [FromHeader(Name = "If-Match")] string? ifMatch, [AsParameters] AssetCall call)
    {
        var expected = RecordVersionHttp.Expected(ifMatch);
        return expected.IsSuccess
            ? Respond(await call.Assets.ChangeAsync(new AssetId(assetId), request, call.CancellationToken, expected.Value).ConfigureAwait(false), call.Response)
            : expected.Error.ToProblem();
    }

    private static async Task<Results<Ok<AssetResponse>, ProblemHttpResult>> MoveAssetAsync(Guid assetId, AssetMoveRequest request, [AsParameters] AssetCall call) =>
        Respond(await call.Assets.MoveAsync(new AssetId(assetId), request.SiteId, call.CancellationToken).ConfigureAwait(false), call.Response);

    private static async Task<Results<Ok<AssetResponse>, ProblemHttpResult>> SetFuelTankAsync(Guid assetId, AssetFuelTankRequest request, [AsParameters] AssetCall call) =>
        Respond(await call.Assets.SetFuelTankAsync(new AssetId(assetId), request.CapacityLitres, call.CancellationToken).ConfigureAwait(false), call.Response);

    private static async Task<Results<Ok<AssetResponse>, ProblemHttpResult>> SetAssetStatusAsync(Guid assetId, AssetStatusRequest request, [AsParameters] AssetCall call) =>
        Respond(await call.Assets.SetStatusAsync(new AssetId(assetId), request.Status, call.CancellationToken).ConfigureAwait(false), call.Response);

    private static async Task<Results<Ok<AssetResponse>, ProblemHttpResult>> SetPhotoAsync(Guid assetId, [AsParameters] PhotoCall call)
    {
        var content = await ReadLimitedAsync(call.Request, call.CancellationToken).ConfigureAwait(false);
        return Respond(await call.Photos.SetPhotoAsync(new AssetId(assetId), content, call.CancellationToken).ConfigureAwait(false), call.Response);
    }

    /// <summary>The request body up to one byte more than a photo may be: enough to refuse; a larger body is never read into memory.</summary>
    private static async Task<ReadOnlyMemory<byte>> ReadLimitedAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var buffer = new byte[AssetPhotos.MaxBytes + 1];
        var length = 0;
        int read;
        while (length < buffer.Length && (read = await request.Body.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false)) > 0)
        {
            length += read;
        }

        return buffer.AsMemory(0, length);
    }

    private static async Task<IResult> PhotoAsync(Guid assetId, HttpContext context, [FromServices] AssetPhotoOperations photos, CancellationToken cancellationToken)
    {
        var result = await photos.PhotoAsync(new AssetId(assetId), cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        // An image only: never sniffed into something else, no active content even if opened directly; private to the caller.
        context.Response.Headers.CacheControl = "private, max-age=3600";
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        var (photo, content) = result.Value;
        return TypedResults.File(content, photo.ContentType, entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{photo.Sha256}\""));
    }

    private static async Task<Results<Ok<AssetResponse>, ProblemHttpResult>> RemovePhotoAsync(
        Guid assetId, HttpResponse response, [FromServices] AssetPhotoOperations photos, CancellationToken cancellationToken) =>
        Respond(await photos.RemovePhotoAsync(new AssetId(assetId), cancellationToken).ConfigureAwait(false), response);

    private static async Task<Results<Ok<AssetResponse>, ProblemHttpResult>> ResolveLabelAsync(
        string label, HttpResponse response, [FromServices] AssetLabelOperations labels, CancellationToken cancellationToken) =>
        Respond(await labels.ResolveLabelAsync(label, cancellationToken).ConfigureAwait(false), response);

    private static async Task<Results<FileContentHttpResult, ProblemHttpResult>> LabelSheetAsync(
        LabelSheetInput request, [FromServices] AssetLabelOperations labels, CancellationToken cancellationToken)
    {
        var result = await labels.LabelSheetAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.File(result.Value, "application/pdf", "asset-labels.pdf") : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<AssetResponse>, ProblemHttpResult>> ReissueLabelAsync(
        Guid assetId, HttpResponse response, [FromServices] AssetLabelOperations labels, CancellationToken cancellationToken) =>
        Respond(await labels.ReissueLabelAsync(new AssetId(assetId), cancellationToken).ConfigureAwait(false), response);

    private static async Task<Results<Ok<MeterListResponse>, ProblemHttpResult>> ListMetersAsync(
        Guid assetId, [FromServices] MeterOperations meters, CancellationToken cancellationToken)
    {
        var result = await meters.ListAsync(new AssetId(assetId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new MeterListResponse([.. result.Value.Select(MeterResponse.From)])) : result.Error.ToProblem();
    }

    private static async Task<Results<Created<MeterResponse>, ProblemHttpResult>> AddMeterAsync(
        Guid assetId, MeterInput request, [FromServices] MeterOperations meters, CancellationToken cancellationToken)
    {
        var result = await meters.AddAsync(new AssetId(assetId), request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/assets/{assetId}/meters/{result.Value.Id}", MeterResponse.From(result.Value))
            : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<MeterResponse>, ProblemHttpResult>> SetMeterStatusAsync(
        Guid assetId, Guid meterId, MeterStatusRequest request, [AsParameters] MeterCall call)
    {
        var result = await call.Meters.SetStatusAsync(new AssetId(assetId), new MeterId(meterId), request.Status, call.CancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(MeterResponse.From(result.Value)) : result.Error.ToProblem();
    }

    private static async Task<Results<Created<ReadingResponse>, ProblemHttpResult>> RecordReadingAsync(
        Guid assetId, Guid meterId, ReadingInput request, [AsParameters] MeterCall call)
    {
        var result = await call.Meters.RecordAsync(new AssetId(assetId), new MeterId(meterId), request, call.CancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/assets/{assetId}/meters/{meterId}/readings", ReadingResponse.From(result.Value))
            : result.Error.ToProblem();
    }

    private static async Task<Results<Created<MeterEventResponse>, ProblemHttpResult>> RecordMeterEventAsync(
        Guid assetId, Guid meterId, MeterEventInput request, [AsParameters] MeterEventCall call)
    {
        var result = await call.Events.RecordEventAsync(new AssetId(assetId), new MeterId(meterId), request, call.CancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/assets/{assetId}/meters/{meterId}/events", MeterEventResponse.From(result.Value))
            : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<MeterEvidenceResponse>, ProblemHttpResult>> UploadMeterEvidenceAsync(
        Guid assetId, Guid meterId, HttpRequest request, [AsParameters] MeterEventCall call)
    {
        var content = await ReadLimitedAsync(request, call.CancellationToken).ConfigureAwait(false);
        var result = await call.Events.UploadEvidenceAsync(new AssetId(assetId), new MeterId(meterId), content, call.CancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new MeterEvidenceResponse(result.Value)) : result.Error.ToProblem();
    }

    private static async Task<IResult> MeterEvidenceAsync(Guid assetId, Guid meterId, string sha256, [AsParameters] MeterFileCall call)
    {
        var (events, context, cancellationToken) = call;
        var result = await events.EvidenceAsync(new AssetId(assetId), new MeterId(meterId), sha256, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        // An image only, as the asset photo: never sniffed into something else, private to the caller, never changes.
        context.Response.Headers.CacheControl = "private, max-age=86400, immutable";
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        return TypedResults.File(result.Value.Content, result.Value.ContentType);
    }

    private static async Task<Results<Ok<MeterEventListResponse>, ProblemHttpResult>> ListMeterEventsAsync(
        Guid assetId, Guid meterId, [FromServices] MeterEventOperations events, CancellationToken cancellationToken)
    {
        var result = await events.EventsAsync(new AssetId(assetId), new MeterId(meterId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new MeterEventListResponse([.. result.Value.Select(MeterEventResponse.From)])) : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<ReadingListResponse>, ProblemHttpResult>> ListReadingsAsync(
        Guid assetId, Guid meterId, [AsParameters] MeterCall call, [AsParameters] PageQuery page)
    {
        var request = new PageRequest(page.Cursor, page.Limit);
        var result = await call.Meters.ReadingsAsync(new AssetId(assetId), new MeterId(meterId), request, call.CancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Ok(new ReadingListResponse([.. result.Value.Items.Select(ReadingResponse.From)], result.Value.NextCursor))
            : result.Error.ToProblem();
    }

    private static Results<Ok<AssetResponse>, ProblemHttpResult> Respond(Karry.SharedKernel.Results.Result<Asset> result, HttpResponse response)
    {
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        response.SetETag(result.Value.Version);
        return TypedResults.Ok(AssetResponse.From(result.Value));
    }
}

public sealed record AssetMoveRequest(Guid? SiteId);

/// <summary>What the host gives an asset handler: the operations, the response (its <c>ETag</c>), the request's cancellation.</summary>
internal readonly record struct AssetCall([property: FromServices] AssetOperations Assets, HttpResponse Response, CancellationToken CancellationToken);

/// <summary>What the host gives a photo handler: the photo operations, the request (its body), the response, the cancellation.</summary>
internal readonly record struct PhotoCall(
    [property: FromServices] AssetPhotoOperations Photos, HttpRequest Request, HttpResponse Response, CancellationToken CancellationToken);

/// <summary>What the host gives a meter handler: the meter operations and the request's cancellation.</summary>
internal readonly record struct MeterCall([property: FromServices] MeterOperations Meters, CancellationToken CancellationToken);

/// <summary>What the host gives a handler of meter events: their operations and the request's cancellation.</summary>
internal readonly record struct MeterEventCall([property: FromServices] MeterEventOperations Events, CancellationToken CancellationToken);

/// <summary>What the host gives a handler of a meter event's photo: the operations, the context (its response headers), the cancellation.</summary>
internal readonly record struct MeterFileCall([property: FromServices] MeterEventOperations Events, HttpContext Context, CancellationToken CancellationToken);

/// <summary>The register's search, as the query string names it (all optional).</summary>
internal readonly record struct AssetSearchQuery(
    [property: FromQuery(Name = "q")] string? Q,
    [property: FromQuery(Name = "siteId")] Guid? SiteId,
    [property: FromQuery(Name = "type")] string? Type,
    [property: FromQuery(Name = "status")] string? Status,
    [property: FromQuery(Name = "cursor")] string? Cursor,
    [property: FromQuery(Name = "limit")] int? Limit);

/// <summary>A page of a list, as the query string names it: the cursor and the size (both optional).</summary>
internal readonly record struct PageQuery([property: FromQuery(Name = "cursor")] Guid? Cursor, [property: FromQuery(Name = "limit")] int? Limit);

/// <summary><c>Status</c>: active, in-repair, idle or disposed.</summary>
public sealed record AssetStatusRequest(string? Status);

/// <summary>The machine's own fuel tank, in litres; null says it has none or it is unknown.</summary>
public sealed record AssetFuelTankRequest(decimal? CapacityLitres);

public sealed record AssetTypeListResponse(IReadOnlyList<AssetTypeResponse> Items);

/// <summary>A machine type: its default meters (<c>hours</c>, <c>km</c>) and component templates; the apps translate the codes.</summary>
public sealed record AssetTypeResponse(string Code, IReadOnlyList<string> DefaultMeters, IReadOnlyList<string> Components)
{
    public static AssetTypeResponse From(AssetType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return new(type.Code, [.. type.DefaultMeters.Select(AssetRules.MeterKindCode)], type.Components);
    }
}

/// <summary>A page of the register, ordered by code; <c>NextCursor</c> is null on the last page.</summary>
public sealed record AssetListResponse(IReadOnlyList<AssetResponse> Items, string? NextCursor);

/// <summary>
/// An asset; <c>Sites</c> lists its arrivals at sites, oldest first (each stay lasts until the next). <c>Label</c> is
/// what its QR label encodes (<c>KRY1:</c> and a random token), for the field app to match a scan offline.
/// </summary>
public sealed record AssetResponse(
    Guid Id, string Code, string Name, string Type, string? Make, string? Model, string? SerialNumber, string? Plate, int? Year, DateOnly? AcquiredOn,
    Guid SiteId, string Status, string Label, AssetPhotoResponse? Photo, IReadOnlyList<SiteAssignmentResponse> Sites, DateTimeOffset CreatedAt, DateTimeOffset ChangedAt,
    DateTimeOffset? DisposedAt, string Version)
{
    /// <summary>What the machine's own fuel tank holds, in litres; null when unknown.</summary>
    public decimal? FuelTankLitres { get; init; }

    public static AssetResponse From(Asset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        return new(asset.Id.Value, asset.Code, asset.Name, asset.Type, asset.Make, asset.Model, asset.SerialNumber, asset.Plate, asset.Year, asset.AcquiredOn,
            asset.SiteId, AssetRules.StatusCode(asset.Status), AssetLabels.Text(asset.LabelToken),
            asset.Photo is { } photo ? new AssetPhotoResponse(photo.Sha256, photo.ContentType, photo.Bytes) : null, [.. asset.Sites.OrderBy(s => s.From).Select(s => new SiteAssignmentResponse(s.SiteId, s.From))],
            asset.CreatedAt, asset.ChangedAt, asset.DisposedAt, RecordVersionHttp.ETag(asset.Version))
        { FuelTankLitres = asset.FuelTankLitres };
    }
}

/// <summary>The asset's photo, served at <c>GET /{assetId}/photo</c>; <c>Sha256</c> changes with it (use it to refresh a cached image).</summary>
public sealed record AssetPhotoResponse(string Sha256, string ContentType, int Bytes);

public sealed record SiteAssignmentResponse(Guid SiteId, DateTimeOffset From);

/// <summary><c>Status</c>: ok or failed (replacement comes with field operations).</summary>
public sealed record MeterStatusRequest(string? Status);

public sealed record MeterListResponse(IReadOnlyList<MeterResponse> Items);

/// <summary>
/// A meter: <c>Kind</c> hours or km, counted in <c>Unit</c> (h, km); <c>LastValue</c> and <c>LastReadAt</c> are its
/// latest reading (the initial one at first); <c>Offset</c> stays 0 until meter replacement (Phase 2).
/// </summary>
public sealed record MeterResponse(
    Guid Id, string Kind, string Unit, decimal InitialReading, DateOnly InstalledOn, string Status, decimal Offset, decimal LastValue, DateTimeOffset LastReadAt,
    DateTimeOffset CreatedAt)
{
    public static MeterResponse From(Meter meter)
    {
        ArgumentNullException.ThrowIfNull(meter);
        return new(meter.Id.Value, AssetRules.MeterKindCode(meter.Kind), MeterRules.UnitCode(meter.Kind), meter.InitialReading, meter.InstalledOn,
            MeterRules.StatusCode(meter.Status), meter.Offset, meter.LastValue, meter.LastReadAt, meter.CreatedAt);
    }
}

/// <summary>A page of readings, newest first; <c>NextCursor</c> is null on the last page.</summary>
public sealed record ReadingListResponse(IReadOnlyList<ReadingResponse> Items, Guid? NextCursor);

/// <summary>A reading: the value shown at <c>ReadAt</c>, received at <c>RecordedAt</c> from <c>RecordedBy</c> (a user subject).</summary>
/// <summary>A meter event; values in the meter's unit, null where the kind has none.</summary>
public sealed record MeterEventResponse(
    Guid Id, string Kind, DateTimeOffset OccurredAt, decimal? ValueBefore, decimal? ValueAfter, string Reason, IReadOnlyList<string> Photos, DateTimeOffset RecordedAt, string? RecordedBy)
{
    public static MeterEventResponse From(MeterEvent meterEvent)
    {
        ArgumentNullException.ThrowIfNull(meterEvent);
        return new(
            meterEvent.Id, MeterRules.EventKindCode(meterEvent.Kind), meterEvent.OccurredAt, meterEvent.ValueBefore, meterEvent.ValueAfter, meterEvent.Reason,
            meterEvent.Photos, meterEvent.RecordedAt, meterEvent.RecordedBy);
    }
}

public sealed record MeterEventListResponse(IReadOnlyList<MeterEventResponse> Items);

/// <summary>An uploaded photo of a meter event: the <c>sha256:</c> reference the event names.</summary>
public sealed record MeterEvidenceResponse(string Photo);

public sealed record ReadingResponse(Guid Id, decimal Value, DateTimeOffset ReadAt, DateTimeOffset RecordedAt, string? RecordedBy)
{
    public static ReadingResponse From(MeterReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        return new(reading.Id, reading.Value, reading.ReadAt, reading.RecordedAt, reading.RecordedBy);
    }
}
