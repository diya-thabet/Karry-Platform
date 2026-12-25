using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Modules;
using Karry.BuildingBlocks.Storage;
using Karry.Modules.FieldOps.Application;
using Karry.Modules.FieldOps.Infrastructure;
using Karry.SharedKernel.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.FieldOps.Api;

/// <summary>
/// Field operations (ADR-0034): shift entries arrive as signed sync commands from the tablets and are stored as
/// append-only versions; the portal reads them here. Routes under <c>/api/v1/fieldops</c>.
/// </summary>
public sealed class FieldOpsModule : IModule
{
    public string Name => "fieldops";

    public IReadOnlyList<PermissionDefinition> Permissions => FieldOpsPermissions.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var connectionString = configuration.GetConnectionString("Karry");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            // Host without a database (some host tests): endpoints still map ([FromServices]) and fail only when called.
            return;
        }

        services.AddFieldOpsInfrastructure(connectionString);
        // The entries' photos are read for the portal (ADR-0038 §2); the same store as Sync's, registered once.
        services.AddEvidenceStore(configuration);
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/entries", SearchEntriesAsync)
            .RequirePermission(FieldOpsPermissions.EntriesRead)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("SearchShiftEntries");

        endpoints.MapGet("/entries/{entryId:guid}", GetEntryAsync)
            .RequirePermission(FieldOpsPermissions.EntriesRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetShiftEntry");

        endpoints.MapGet("/entries/{entryId:guid}/photos/{sha256}", GetEntryPhotoAsync)
            .RequirePermission(FieldOpsPermissions.EntriesRead)
            .Produces(StatusCodes.Status200OK, contentType: "image/webp")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("GetShiftEntryPhoto");

        endpoints.MapGet("/checklists", ListChecklistsAsync)
            .RequirePermission(FieldOpsPermissions.ChecklistsRead)
            .WithName("ListChecklists");

        endpoints.MapGet("/checklists/{assetType}/versions", ListChecklistVersionsAsync)
            .RequirePermission(FieldOpsPermissions.ChecklistsRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListChecklistVersions");

        endpoints.MapPost("/checklists/{assetType}/versions", PublishChecklistAsync)
            .RequirePermission(FieldOpsPermissions.ChecklistsManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("PublishChecklist");

        endpoints.MapGet("/holds", ListHoldsAsync)
            .RequirePermission(FieldOpsPermissions.EntriesRead)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("ListHolds");

        endpoints.MapPost("/holds/{holdId:guid}/release", ReleaseHoldAsync)
            .RequirePermission(FieldOpsPermissions.HoldsRelease)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ReleaseHold");
    }

    /// <summary>Held machines of the caller's sites (status <c>open</c> by default, <c>released</c> or <c>all</c>), newest first, at most 200.</summary>
    private static async Task<Results<Ok<HoldListResponse>, ProblemHttpResult>> ListHoldsAsync(
        Guid? siteId, string? status, [FromServices] SafetyHolds holds, CancellationToken cancellationToken)
    {
        var result = await holds.ListAsync(siteId, status, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new HoldListResponse([.. result.Value.Select(HoldResponse.From)])) : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<HoldReleaseResponse>, ProblemHttpResult>> ReleaseHoldAsync(
        Guid holdId, ReleaseHold body, [FromServices] SafetyHolds holds, CancellationToken cancellationToken)
    {
        var result = await holds.ReleaseAsync(holdId, body, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(result.Value.ToResponse()) : result.Error.ToProblem();
    }

    private static async Task<Ok<ChecklistListResponse>> ListChecklistsAsync([FromServices] ChecklistTemplates checklists, CancellationToken cancellationToken) =>
        TypedResults.Ok(new ChecklistListResponse([.. (await checklists.LatestAsync(cancellationToken).ConfigureAwait(false)).Select(ChecklistResponse.From)]));

    private static async Task<Results<Ok<ChecklistListResponse>, ProblemHttpResult>> ListChecklistVersionsAsync(
        string assetType, [FromServices] ChecklistTemplates checklists, CancellationToken cancellationToken)
    {
        var result = await checklists.VersionsAsync(assetType, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new ChecklistListResponse([.. result.Value.Select(ChecklistResponse.From)])) : result.Error.ToProblem();
    }

    private static async Task<Results<Created<ChecklistResponse>, ProblemHttpResult>> PublishChecklistAsync(
        string assetType, PublishChecklist body, [FromServices] ChecklistTemplates checklists, CancellationToken cancellationToken)
    {
        var result = await checklists.PublishAsync(assetType, body, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/fieldops/checklists/{result.Value.AssetType}/versions", ChecklistResponse.From(result.Value))
            : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<ShiftEntryListResponse>, ProblemHttpResult>> SearchEntriesAsync(
        [AsParameters] EntrySearchCall call, [FromServices] EntryReading entries, CancellationToken cancellationToken)
    {
        var result = await entries.SearchAsync(call.Search(), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Ok(new ShiftEntryListResponse([.. result.Value.Items.Select(ShiftEntryResponse.From)], result.Value.NextCursor))
            : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<ShiftEntryDetailResponse>, ProblemHttpResult>> GetEntryAsync(
        Guid entryId, [FromServices] EntryReading entries, CancellationToken cancellationToken)
    {
        var result = await entries.DetailAsync(entryId, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Ok(new ShiftEntryDetailResponse(ShiftEntryResponse.From(result.Value.Versions[^1]), [.. result.Value.Versions.Select(ShiftEntryResponse.From)])
            {
                PreviousOnMeter = result.Value.PreviousOnMeter is { } previous ? ShiftEntryResponse.From(previous) : null,
            })
            : result.Error.ToProblem();
    }

    /// <summary>
    /// A photo the entry names (its start or end photo; <c>sha256</c> with or without the <c>sha256:</c> prefix), for a
    /// person who sees the entry (ADR-0038 §2). The portal fetches it with the person's token and shows it as a
    /// <c>blob:</c> URL.
    /// </summary>
    private static async Task<IResult> GetEntryPhotoAsync(
        [AsParameters] EntryPhotoCall call, HttpResponse response, [FromServices] EntryReading entries, CancellationToken cancellationToken)
    {
        var result = await entries.PhotoAsync(call.EntryId, call.Sha256, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        // An image only, as the meter photos of Assets: never sniffed into something else, private to the caller, never changes.
        response.Headers.CacheControl = "private, max-age=86400, immutable";
        response.Headers.ContentSecurityPolicy = "default-src 'none'";
        response.Headers.XContentTypeOptions = "nosniff";
        return TypedResults.File(result.Value.Content, result.Value.ContentType);
    }
}
