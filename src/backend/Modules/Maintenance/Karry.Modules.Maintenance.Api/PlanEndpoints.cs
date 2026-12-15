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

/// <summary>Preventive plans (US-P4-MNT-07): what is done every so many hours, kilometres or days.</summary>
internal static class PlanEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/plans", ListAsync)
            .RequirePermission(MaintenancePermissions.WorkOrdersRead)
            .RequiresFeature(Features.Maintenance)
            .WithName("ListMaintenancePlans");

        endpoints.MapGet("/plans/{planId:guid}", GetAsync)
            .RequirePermission(MaintenancePermissions.WorkOrdersRead)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetMaintenancePlan");

        endpoints.MapPost("/plans", CreateAsync)
            .RequirePermission(MaintenancePermissions.PlansManage)
            .RequiresFeature(Features.Maintenance)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("CreateMaintenancePlan");

        endpoints.MapPut("/plans/{planId:guid}", ReviseAsync)
            .RequirePermission(MaintenancePermissions.PlansManage)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ReviseMaintenancePlan");

        endpoints.MapPost("/plans/{planId:guid}/archive", ArchiveAsync)
            .RequirePermission(MaintenancePermissions.PlansManage)
            .RequiresFeature(Features.Maintenance)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ArchiveMaintenancePlan");
    }

    private static async Task<Ok<MaintenancePlanListResponse>> ListAsync(
        [FromQuery(Name = "archived")] bool? archived, [FromServices] PlanOperations plans, CancellationToken cancellationToken) =>
        TypedResults.Ok(new MaintenancePlanListResponse([.. (await plans.ListAsync(archived == true, cancellationToken).ConfigureAwait(false)).Select(MaintenancePlanResponse.From)]));

    private static async Task<Results<Ok<MaintenancePlanResponse>, ProblemHttpResult>> GetAsync(
        Guid planId, [FromServices] PlanOperations plans, CancellationToken cancellationToken) =>
        Reply(await plans.GetAsync(new PlanId(planId), cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Created<MaintenancePlanResponse>, ProblemHttpResult>> CreateAsync(
        MaintenancePlanInput request, [FromServices] PlanOperations plans, CancellationToken cancellationToken)
    {
        var made = await plans.CreateAsync(request, cancellationToken).ConfigureAwait(false);
        return made.IsSuccess ? TypedResults.Created($"/api/v1/maintenance/plans/{made.Value.Id.Value}", MaintenancePlanResponse.From(made.Value)) : made.Error.ToProblem();
    }

    private static async Task<Results<Ok<MaintenancePlanResponse>, ProblemHttpResult>> ReviseAsync(
        Guid planId, MaintenancePlanInput request, [FromServices] PlanOperations plans, CancellationToken cancellationToken) =>
        Reply(await plans.ReviseAsync(new PlanId(planId), request, cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Ok<MaintenancePlanResponse>, ProblemHttpResult>> ArchiveAsync(
        Guid planId, [FromServices] PlanOperations plans, CancellationToken cancellationToken) =>
        Reply(await plans.ArchiveAsync(new PlanId(planId), cancellationToken).ConfigureAwait(false));

    private static Results<Ok<MaintenancePlanResponse>, ProblemHttpResult> Reply(Result<PreventivePlan> result) =>
        result.IsSuccess ? TypedResults.Ok(MaintenancePlanResponse.From(result.Value)) : result.Error.ToProblem();
}

public sealed record MaintenancePlanListResponse(IReadOnlyList<MaintenancePlanResponse> Items);

public sealed record MaintenancePlanIntervalResponse(decimal? Use, string? Unit, int? Days);

public sealed record MaintenancePlanTaskResponse
{
    public required Guid Id { get; init; }

    public required string Name { get; init; }

    public required MaintenancePlanIntervalResponse Interval { get; init; }

    public required IReadOnlyList<string> Checklist { get; init; }

    public required IReadOnlyList<KitLine> Kit { get; init; }

    public int? EstimatedMinutes { get; init; }

    public Guid? Replaces { get; init; }
}

/// <summary>A plan: for one machine type (<c>AssetType</c>) or one machine (<c>AssetId</c>, with its site).</summary>
public sealed record MaintenancePlanResponse
{
    public required Guid Id { get; init; }

    public required string Name { get; init; }

    public string? AssetType { get; init; }

    public Guid? AssetId { get; init; }

    public Guid? SiteId { get; init; }

    public required bool Archived { get; init; }

    public required IReadOnlyList<MaintenancePlanTaskResponse> Tasks { get; init; }

    public static MaintenancePlanResponse From(PreventivePlan plan) => new()
    {
        Id = plan.Id.Value,
        Name = plan.Name,
        AssetType = plan.AssetType,
        AssetId = plan.AssetId,
        SiteId = plan.SiteId,
        Archived = plan.IsArchived,
        Tasks = [.. plan.Tasks.Select(t => new MaintenancePlanTaskResponse
        {
            Id = t.Id,
            Name = t.Name,
            Interval = new MaintenancePlanIntervalResponse(t.Interval.Use, t.Interval.Unit, t.Interval.Days),
            Checklist = t.Checklist,
            Kit = t.Kit,
            EstimatedMinutes = t.EstimatedMinutes,
            Replaces = t.Replaces,
        })],
    };
}
