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

        endpoints.MapGet("/plans/due", DueAsync)
            .RequirePermission(MaintenancePermissions.WorkOrdersRead)
            .RequiresFeature(Features.Maintenance)
            .WithName("ListDueMaintenance");

        endpoints.MapGet("/plans/window", WindowAsync)
            .RequirePermission(MaintenancePermissions.WorkOrdersRead)
            .RequiresFeature(Features.Maintenance)
            .WithName("GetDueWindow");

        endpoints.MapPut("/plans/window", SaveWindowAsync)
            .RequirePermission(MaintenancePermissions.SettingsManage)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("SaveDueWindow");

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

        endpoints.MapPut("/plans/{planId:guid}/baselines", BaselineAsync)
            .RequirePermission(MaintenancePermissions.PlansManage)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("SetPlanBaseline");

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
        MaintenancePlanInput request, [AsParameters] PlanEdit edit, [FromServices] PlanOperations plans, CancellationToken cancellationToken)
    {
        var expected = RecordVersionHttp.Expected(edit.IfMatch);
        return expected.IsSuccess
            ? Reply(await plans.ReviseAsync(new HeldPlan(new PlanId(edit.PlanId), expected.Value), request, cancellationToken).ConfigureAwait(false))
            : expected.Error.ToProblem();
    }

    private static async Task<Results<Ok<MaintenancePlanResponse>, ProblemHttpResult>> ArchiveAsync(
        Guid planId, [FromServices] PlanOperations plans, CancellationToken cancellationToken) =>
        Reply(await plans.ArchiveAsync(new PlanId(planId), cancellationToken).ConfigureAwait(false));

    private static async Task<Ok<DueListResponse>> DueAsync([FromServices] PlanDue due, CancellationToken cancellationToken) =>
        TypedResults.Ok(new DueListResponse([.. (await due.ListAsync(cancellationToken).ConfigureAwait(false)).Select(DueItemResponse.From)]));

    private static async Task<Ok<DueWindowResponse>> WindowAsync([FromServices] PlanWindows windows, CancellationToken cancellationToken) =>
        TypedResults.Ok(DueWindowResponse.From(await windows.CurrentAsync(cancellationToken).ConfigureAwait(false)));

    private static async Task<Results<Ok<DueWindowResponse>, ProblemHttpResult>> SaveWindowAsync(
        DueWindowInput request, [FromServices] PlanWindows windows, CancellationToken cancellationToken)
    {
        var saved = await windows.SaveAsync(request, cancellationToken).ConfigureAwait(false);
        return saved.IsSuccess ? TypedResults.Ok(DueWindowResponse.From(saved.Value)) : saved.Error.ToProblem();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> BaselineAsync(
        Guid planId, BaselineInput request, [FromServices] PlanDue due, CancellationToken cancellationToken)
    {
        var set = await due.SetBaselineAsync(new PlanId(planId), request, cancellationToken).ConfigureAwait(false);
        return set.IsSuccess ? TypedResults.NoContent() : set.Error.ToProblem();
    }

    private static Results<Ok<MaintenancePlanResponse>, ProblemHttpResult> Reply(Result<PreventivePlan> result) =>
        result.IsSuccess ? TypedResults.Ok(MaintenancePlanResponse.From(result.Value)) : result.Error.ToProblem();
}

/// <summary>A plan's form saved. <c>If-Match</c>: the <c>version</c> it was filled from; a newer plan is a 409 (H-C1).</summary>
internal sealed class PlanEdit
{
    [FromRoute]
    public Guid PlanId { get; set; }

    [FromHeader(Name = "If-Match")]
    public string? IfMatch { get; set; }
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

    /// <summary>Sent back as <c>If-Match</c> when the plan is changed.</summary>
    public required string Version { get; init; }

    public required string Name { get; init; }

    public string? AssetType { get; init; }

    public Guid? AssetId { get; init; }

    public Guid? SiteId { get; init; }

    public required bool Archived { get; init; }

    public required IReadOnlyList<MaintenancePlanTaskResponse> Tasks { get; init; }

    public static MaintenancePlanResponse From(PreventivePlan plan) => new()
    {
        Id = plan.Id.Value,
        Version = RecordVersionHttp.ETag(plan.Version),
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

public sealed record DueWindowResponse(int Days, int SharePercent)
{
    public static DueWindowResponse From(DueWindow window) => new(window.Days, window.SharePercent);
}

public sealed record DueListResponse(IReadOnlyList<DueItemResponse> Items);

/// <summary>One task on one machine: <c>State</c> is ok, due_soon, overdue or not_applicable; what is left is in use (<c>Unit</c>) and days.</summary>
public sealed record DueItemResponse
{
    public required Guid PlanId { get; init; }

    public required string PlanName { get; init; }

    public required Guid TaskId { get; init; }

    public required string TaskName { get; init; }

    public required Guid AssetId { get; init; }

    public required string AssetCode { get; init; }

    public Guid? SiteId { get; init; }

    public required string State { get; init; }

    public decimal? UseLeft { get; init; }

    public string? Unit { get; init; }

    public int? DaysLeft { get; init; }

    /// <summary>The day the interval counts from; null when no baseline is kept yet.</summary>
    public DateOnly? Since { get; init; }

    public Guid? OpenWorkOrderId { get; init; }

    public static DueItemResponse From(DueItem item) => new()
    {
        PlanId = item.Plan.Id.Value,
        PlanName = item.Plan.Name,
        TaskId = item.Task.Id,
        TaskName = item.Task.Name,
        AssetId = item.Machine.Machine.AssetId,
        AssetCode = item.Machine.Machine.Code,
        SiteId = item.Plan.SiteId ?? (item.Machine.Machine.Sites.Count > 0 ? item.Machine.Machine.Sites[^1].SiteId : null),
        State = item.Due.State switch { DueState.DueSoon => "due_soon", DueState.NotApplicable => "not_applicable", var other => other.ToString().ToLowerInvariant() },
        UseLeft = item.Due.UseLeft,
        Unit = item.Task.Interval.Unit,
        DaysLeft = item.Due.DaysLeft,
        Since = item.Since,
        OpenWorkOrderId = item.OpenWorkOrder,
    };
}
