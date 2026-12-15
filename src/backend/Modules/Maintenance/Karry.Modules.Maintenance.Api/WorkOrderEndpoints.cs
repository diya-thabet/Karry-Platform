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

/// <summary>Work orders, from the request to the closing (US-P4-MNT-08).</summary>
internal static class WorkOrderEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/work-orders", ListAsync)
            .RequirePermission(MaintenancePermissions.WorkOrdersRead)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("ListWorkOrders");

        endpoints.MapGet("/work-orders/{workOrderId:guid}", GetAsync)
            .RequirePermission(MaintenancePermissions.WorkOrdersRead)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetWorkOrder");

        endpoints.MapPost("/work-orders", RequestAsync)
            .RequirePermission(MaintenancePermissions.WorkOrdersRequest)
            .RequiresFeature(Features.Maintenance)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RequestWork");

        endpoints.MapPost("/work-orders/{workOrderId:guid}/actions", ActAsync)
            .RequirePermission(MaintenancePermissions.WorkOrdersRead)
            .RequiresFeature(Features.Maintenance)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ActOnWorkOrder");

        endpoints.MapPut("/work-orders/{workOrderId:guid}/report", ReportAsync)
            .RequirePermission(MaintenancePermissions.WorkOrdersRead)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ReportOnWorkOrder");
    }

    /// <summary><c>status</c> and <c>assetId</c> narrow the list; the newest 500 of the caller's sites.</summary>
    private static async Task<Results<Ok<WorkOrderListResponse>, ProblemHttpResult>> ListAsync(
        [AsParameters] WorkOrderListQuery query, [FromServices] WorkOrderOperations operations, CancellationToken cancellationToken)
    {
        if (query.Status is { } text && !Enum.TryParse<WorkOrderStatus>(text.Replace("_", "", StringComparison.Ordinal), ignoreCase: true, out _))
        {
            return WorkRequests.TypeInvalid.ToProblem();
        }

        var status = query.Status is { } name ? Enum.Parse<WorkOrderStatus>(name.Replace("_", "", StringComparison.Ordinal), ignoreCase: true) : (WorkOrderStatus?)null;
        var found = await operations.ListAsync(new WorkOrderFilter(status, query.AssetId), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new WorkOrderListResponse([.. found.Select(WorkOrderResponse.From)]));
    }

    private static async Task<Results<Ok<WorkOrderResponse>, ProblemHttpResult>> GetAsync(
        Guid workOrderId, [FromServices] WorkOrderOperations operations, CancellationToken cancellationToken) =>
        Reply(await operations.GetAsync(new WorkOrderId(workOrderId), cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Created<WorkOrderResponse>, ProblemHttpResult>> RequestAsync(
        RequestWorkInput request, [FromServices] WorkOrderOperations operations, CancellationToken cancellationToken)
    {
        var result = await operations.RequestAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/maintenance/work-orders/{result.Value.Id.Value}", WorkOrderResponse.From(result.Value))
            : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<WorkOrderResponse>, ProblemHttpResult>> ActAsync(
        Guid workOrderId, WorkStepInput request, [FromServices] WorkOrderOperations operations, CancellationToken cancellationToken) =>
        Reply(await operations.ActAsync(new WorkOrderId(workOrderId), request, cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Ok<WorkOrderResponse>, ProblemHttpResult>> ReportAsync(
        Guid workOrderId, WorkReportInput request, [FromServices] WorkOrderOperations operations, CancellationToken cancellationToken) =>
        Reply(await operations.ReportAsync(new WorkOrderId(workOrderId), request, cancellationToken).ConfigureAwait(false));

    private static Results<Ok<WorkOrderResponse>, ProblemHttpResult> Reply(Karry.SharedKernel.Results.Result<WorkOrder> result) =>
        result.IsSuccess ? TypedResults.Ok(WorkOrderResponse.From(result.Value)) : result.Error.ToProblem();
}

internal sealed record WorkOrderListQuery([FromQuery(Name = "status")] string? Status, [FromQuery(Name = "assetId")] Guid? AssetId);

public sealed record WorkOrderListResponse(IReadOnlyList<WorkOrderResponse> Items);

public sealed record WorkOrderResponse
{
    public required Guid Id { get; init; }

    public required string Number { get; init; }

    public required string Status { get; init; }

    public required string Type { get; init; }

    public required string Priority { get; init; }

    public required Guid AssetId { get; init; }

    public required string AssetCode { get; init; }

    public required Guid SiteId { get; init; }

    public required string Description { get; init; }

    public required bool DowntimeRequired { get; init; }

    public required IReadOnlyList<WorkTask> Tasks { get; init; }

    public WorkPlan? Plan { get; init; }

    public required IReadOnlyList<LabourLine> Labour { get; init; }

    public required IReadOnlyList<PartLine> Parts { get; init; }

    public PartToReplace? Replacement { get; init; }

    public string? Reason { get; init; }

    public string? RequestedBy { get; init; }

    public required DateTimeOffset RequestedAt { get; init; }

    public static WorkOrderResponse From(WorkOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return new()
        {
            Id = order.Id.Value,
            Number = order.Number,
            Status = Name(order.Status),
            Type = Name(order.Type),
            Priority = Name(order.Priority),
            AssetId = order.AssetId,
            AssetCode = order.AssetCode,
            SiteId = order.SiteId,
            Description = order.Description,
            DowntimeRequired = order.DowntimeRequired,
            Tasks = order.Tasks,
            Plan = order.Plan,
            Labour = order.Labour,
            Parts = order.Parts,
            Replacement = order.Replacement,
            Reason = order.Reason,
            RequestedBy = order.RequestedBy,
            RequestedAt = order.RequestedAt,
        };
    }

    /// <summary>The words of the API: lower case, <c>in_progress</c> for a state of two words.</summary>
    private static string Name<T>(T value) where T : struct, Enum =>
        string.Concat(value.ToString().Select((c, at) => char.IsUpper(c) && at > 0 ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));
}
