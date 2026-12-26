using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Entitlements;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Maintenance.Api;

/// <summary>The times a machine was down (US-P4-MNT-11).</summary>
internal static class DowntimeEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/assets/{assetId:guid}/downtime", ListAsync)
            .RequirePermission(MaintenancePermissions.InstallationsRead)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListMachineDowntime");

        endpoints.MapPost("/downtime", RecordAsync)
            .RequirePermission(MaintenancePermissions.InstallationsManage)
            .RequiresFeature(Features.Maintenance)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("RecordDowntime");

        endpoints.MapPut("/downtime/{downtimeId:guid}/cause", CorrectAsync)
            .RequirePermission(MaintenancePermissions.InstallationsManage)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("CorrectDowntimeCause");

        endpoints.MapPut("/downtime/{downtimeId:guid}/end", EndAsync)
            .RequirePermission(MaintenancePermissions.InstallationsManage)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("EndDowntime");
    }

    private static async Task<Results<Ok<DowntimeListResponse>, ProblemHttpResult>> ListAsync(
        Guid assetId, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromServices] DowntimeOperations operations, CancellationToken cancellationToken)
    {
        var found = await operations.ListAsync(assetId, from, to, cancellationToken).ConfigureAwait(false);
        return found.IsSuccess ? TypedResults.Ok(new DowntimeListResponse(found.Value.SiteId, [.. found.Value.Events.Select(DowntimeResponse.From)])) : found.Error.ToProblem();
    }

    private static async Task<Results<Created<DowntimeResponse>, ProblemHttpResult>> RecordAsync(
        DowntimeInput request, [FromServices] DowntimeOperations operations, CancellationToken cancellationToken)
    {
        var recorded = await operations.RecordAsync(request, cancellationToken).ConfigureAwait(false);
        return recorded.IsSuccess ? TypedResults.Created($"/api/v1/maintenance/downtime/{recorded.Value.Id}", DowntimeResponse.From(recorded.Value)) : recorded.Error.ToProblem();
    }

    private static async Task<Results<Ok<DowntimeResponse>, ProblemHttpResult>> CorrectAsync(
        Guid downtimeId, DowntimeCorrection request, [FromServices] DowntimeOperations operations, CancellationToken cancellationToken)
    {
        var corrected = await operations.CorrectAsync(downtimeId, request, cancellationToken).ConfigureAwait(false);
        return corrected.IsSuccess ? TypedResults.Ok(DowntimeResponse.From(corrected.Value)) : corrected.Error.ToProblem();
    }

    private static async Task<Results<Ok<DowntimeResponse>, ProblemHttpResult>> EndAsync(
        Guid downtimeId, DowntimeEnd request, [FromServices] DowntimeOperations operations, CancellationToken cancellationToken)
    {
        var ended = await operations.EndAsync(downtimeId, request, cancellationToken).ConfigureAwait(false);
        return ended.IsSuccess ? TypedResults.Ok(DowntimeResponse.From(ended.Value)) : ended.Error.ToProblem();
    }
}

public sealed record DowntimeListResponse(Guid? SiteId, IReadOnlyList<DowntimeResponse> Items);

/// <summary>A time a machine was down; <c>endedAt</c> is empty while it still is.</summary>
public sealed record DowntimeResponse
{
    public required Guid Id { get; init; }

    public required Guid AssetId { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset? EndedAt { get; init; }

    public required string Cause { get; init; }

    public required string Source { get; init; }

    public Guid? WorkOrderId { get; init; }

    /// <summary>The start is an approximation (a shift stoppage knows minutes, not a start).</summary>
    public required bool Placed { get; init; }

    public required string Note { get; init; }

    internal static DowntimeResponse From(DowntimeEvent d) => new()
    {
        Id = d.Id,
        AssetId = d.AssetId,
        StartedAt = d.StartedAt,
        EndedAt = d.EndedAt,
        Cause = d.Cause,
        Source = d.Source,
        WorkOrderId = d.WorkOrderId,
        Placed = d.Placed,
        Note = d.Note,
    };
}
