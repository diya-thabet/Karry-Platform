using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Authorization;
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

        endpoints.MapGet("/work-orders/backlog", BacklogAsync)
            .RequirePermission(MaintenancePermissions.WorkOrdersRead)
            .RequiresFeature(Features.Maintenance)
            .WithName("GetWorkBacklog");

        endpoints.MapGet("/work-orders/{workOrderId:guid}", GetAsync)
            .RequirePermission(MaintenancePermissions.WorkOrdersRead)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetWorkOrder");

        // Deprecated: the first version of the picker. Kept (removing a route breaks the contract) but only for those who plan
        // work; use the mechanics of the work order. Removed with the next version of the contract.
        endpoints.MapGet("/work-orders/people", PeopleAsync)
            .RequirePermission(MaintenancePermissions.WorkOrdersManage)
            .RequiresFeature(Features.Maintenance)
            .WithName("ListWorkPeople");

        endpoints.MapGet("/work-orders/{workOrderId:guid}/mechanics", MechanicsAsync)
            .RequirePermission(MaintenancePermissions.WorkOrdersRead)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListWorkMechanics");

        endpoints.MapGet("/work-orders/{workOrderId:guid}/issued-pieces", PiecesAsync)
            .RequirePermission(MaintenancePermissions.WorkOrdersRead)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListIssuedPieces");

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

        endpoints.MapPut("/work-orders/{workOrderId:guid}/costs", CostAsync)
            .RequirePermission(MaintenancePermissions.WorkOrdersRead)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("CostWorkOrder");

        endpoints.MapPut("/work-orders/{workOrderId:guid}/report", ReportAsync)
            .RequirePermission(MaintenancePermissions.WorkOrdersRead)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ReportOnWorkOrder");
    }

    private static async Task<Ok<WorkBacklogResponse>> BacklogAsync(
        [FromQuery] Guid? siteId, [FromServices] WorkOrderOperations operations, [FromServices] TimeProvider clock, CancellationToken cancellationToken)
    {
        var backlog = await operations.BacklogAsync(siteId, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new WorkBacklogResponse(backlog.Week, backlog.Month, backlog.Older));
    }

    /// <summary><c>status</c> and <c>assetId</c> narrow the list; the newest 500 of the caller's sites.</summary>
    private static async Task<Results<Ok<WorkOrderListResponse>, ProblemHttpResult>> ListAsync(
        [AsParameters] WorkOrderListQuery query, [AsParameters] WorkOrderServices services, CancellationToken cancellationToken)
    {
        if (query.Status is { } text && !Enum.TryParse<WorkOrderStatus>(text.Replace("_", "", StringComparison.Ordinal), ignoreCase: true, out _))
        {
            return WorkRequests.TypeInvalid.ToProblem();
        }

        var status = query.Status is { } name ? Enum.Parse<WorkOrderStatus>(name.Replace("_", "", StringComparison.Ordinal), ignoreCase: true) : (WorkOrderStatus?)null;
        var found = await services.Operations.ListAsync(new WorkOrderFilter(status, query.AssetId), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new WorkOrderListResponse(await services.RespondAllAsync(found.Items, cancellationToken).ConfigureAwait(false), found.More));
    }

    private static async Task<Ok<WorkPeopleResponse>> PeopleAsync([FromServices] WorkMechanics mechanics, CancellationToken cancellationToken) =>
        TypedResults.Ok(new WorkPeopleResponse(await mechanics.EveryoneAsync(cancellationToken).ConfigureAwait(false)));

    /// <summary>The mechanics the work order is planned for, by name, and for a planner those it may be planned for.</summary>
    private static async Task<Results<Ok<WorkMechanicsResponse>, ProblemHttpResult>> MechanicsAsync(
        Guid workOrderId, [AsParameters] WorkOrderServices services, CancellationToken cancellationToken)
    {
        var found = await services.Operations.MechanicsAsync(new WorkOrderId(workOrderId), cancellationToken).ConfigureAwait(false);
        return found.IsSuccess ? TypedResults.Ok(new WorkMechanicsResponse(found.Value.Planned, found.Value.Candidates)) : found.Error.ToProblem();
    }

    /// <summary>The pieces with a serial number issued to the work order that can still be fitted.</summary>
    private static async Task<Results<Ok<IssuedPiecesResponse>, ProblemHttpResult>> PiecesAsync(Guid workOrderId, [FromServices] WorkPieces pieces, CancellationToken cancellationToken)
    {
        var found = await pieces.OfAsync(new WorkOrderId(workOrderId), cancellationToken).ConfigureAwait(false);
        return found.IsSuccess ? TypedResults.Ok(new IssuedPiecesResponse([.. found.Value.Select(piece => new IssuedPieceResponse(piece.ItemCode, piece.Serial))])) : found.Error.ToProblem();
    }

    private static async Task<Results<Ok<WorkOrderResponse>, ProblemHttpResult>> GetAsync(
        Guid workOrderId, [AsParameters] WorkOrderServices services, CancellationToken cancellationToken) =>
        await services.ReplyAsync(await services.Operations.GetAsync(new WorkOrderId(workOrderId), cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    private static async Task<Results<Created<WorkOrderResponse>, ProblemHttpResult>> RequestAsync(
        RequestWorkInput request, [AsParameters] WorkOrderServices services, CancellationToken cancellationToken)
    {
        var result = await services.Operations.RequestAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/maintenance/work-orders/{result.Value.Id.Value}", await services.RespondAsync(result.Value, cancellationToken).ConfigureAwait(false))
            : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<WorkOrderResponse>, ProblemHttpResult>> ActAsync(
        Guid workOrderId, WorkStepInput request, [AsParameters] WorkOrderServices services, CancellationToken cancellationToken) =>
        await services.ReplyAsync(await services.Operations.ActAsync(new WorkOrderId(workOrderId), request, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    private static async Task<Results<Ok<WorkOrderResponse>, ProblemHttpResult>> ReportAsync(
        WorkReportInput request, [AsParameters] WorkOrderEdit edit, [AsParameters] WorkOrderServices services) =>
        await edit.ReplyAsync(services, held => services.Operations.ReportAsync(held, request, edit.Aborted)).ConfigureAwait(false);

    private static async Task<Results<Ok<WorkOrderResponse>, ProblemHttpResult>> CostAsync(
        WorkCostsInput request, [AsParameters] WorkOrderEdit edit, [AsParameters] WorkOrderServices services) =>
        await edit.ReplyAsync(services, held => services.Operations.CostAsync(held, request, edit.Aborted)).ConfigureAwait(false);
}

/// <summary>
/// A form saved on a work order. <c>If-Match</c>: the <c>version</c> the form was filled from; a newer work order is a 409
/// (H-C1), so what a mechanic reported meanwhile is not replaced by what the form still showed.
/// </summary>
internal sealed class WorkOrderEdit
{
    [FromRoute]
    public Guid WorkOrderId { get; set; }

    [FromHeader(Name = "If-Match")]
    public string? IfMatch { get; set; }

    public HttpContext Context { get; set; } = null!;

    public CancellationToken Aborted => Context.RequestAborted;

    public async Task<Results<Ok<WorkOrderResponse>, ProblemHttpResult>> ReplyAsync(
        WorkOrderServices services, Func<HeldWorkOrder, Task<Karry.SharedKernel.Results.Result<WorkOrder>>> save)
    {
        var expected = RecordVersionHttp.Expected(IfMatch);
        return expected.IsSuccess
            ? await services.ReplyAsync(await save(new HeldWorkOrder(new WorkOrderId(WorkOrderId), expected.Value)).ConfigureAwait(false), Aborted).ConfigureAwait(false)
            : expected.Error.ToProblem();
    }
}

/// <summary>What an endpoint needs: the operations, and the caller's right to see what a work order cost.</summary>
internal sealed record WorkOrderServices([FromServices] WorkOrderOperations Operations, [FromServices] WorkOrderView View)
{
    public async Task<WorkOrderResponse> RespondAsync(WorkOrder order, CancellationToken cancellationToken) =>
        (await RespondAllAsync([order], cancellationToken).ConfigureAwait(false))[0];

    public async Task<Results<Ok<WorkOrderResponse>, ProblemHttpResult>> ReplyAsync(Karry.SharedKernel.Results.Result<WorkOrder> result, CancellationToken cancellationToken) =>
        result.IsSuccess ? TypedResults.Ok(await RespondAsync(result.Value, cancellationToken).ConfigureAwait(false)) : result.Error.ToProblem();

    /// <summary>The work orders with what was issued to them, asked for once.</summary>
    public async Task<IReadOnlyList<WorkOrderResponse>> RespondAllAsync(IReadOnlyList<WorkOrder> orders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(orders);
        var issued = await View.Issued.OfOrdersAsync([.. orders.Select(order => order.Id.Value)], cancellationToken).ConfigureAwait(false);
        return [.. orders.Select(order => WorkOrderResponse.From(order, View.Access.MayPrice(order)) with
        {
            IssuedPartsCurrency = issued.GetValueOrDefault(order.Id.Value)?[0].Currency,
            IssuedPartsCost = issued.GetValueOrDefault(order.Id.Value)?[0].Amount,
            IssuedParts = issued.GetValueOrDefault(order.Id.Value),
        })];
    }
}

internal sealed record WorkOrderListQuery([FromQuery(Name = "status")] string? Status, [FromQuery(Name = "assetId")] Guid? AssetId);

public sealed record WorkPeopleResponse(IReadOnlyList<WorkPerson> Items);

public sealed record WorkMechanicsResponse(IReadOnlyList<WorkPerson> Planned, IReadOnlyList<WorkPerson> Candidates);

public sealed record IssuedPieceResponse(string ItemCode, string Serial);

public sealed record IssuedPiecesResponse(IReadOnlyList<IssuedPieceResponse> Items);

/// <summary>The newest work orders asked for; <c>More</c> when there are older ones the list leaves out.</summary>
public sealed record WorkOrderListResponse(IReadOnlyList<WorkOrderResponse> Items, bool More);

/// <summary>
/// A work order. The cost fields are the sensitive field <c>maintenance.workorders.cost</c>, masked by site; <c>Priceable</c>
/// says whether the caller may enter them.
/// </summary>
public sealed record WorkOrderResponse : ISiteScoped
{
    public required Guid Id { get; init; }

    /// <summary>Sent back as <c>If-Match</c> with a report or its costs.</summary>
    public required string Version { get; init; }

    public required string Number { get; init; }

    public required string Status { get; init; }

    public required string Type { get; init; }

    public required string Priority { get; init; }

    public required Guid AssetId { get; init; }

    public required string AssetCode { get; init; }

    public required Guid SiteId { get; init; }

    Guid? ISiteScoped.SiteId => SiteId;

    public required string Description { get; init; }

    public required bool DowntimeRequired { get; init; }

    /// <summary>The machine stopped when a breakdown was reported from the tablet.</summary>
    public required bool MachineStopped { get; init; }

    /// <summary>The photos reported with the request, as <c>sha256:</c> references.</summary>
    public required IReadOnlyList<string> Photos { get; init; }

    public required IReadOnlyList<WorkTask> Tasks { get; init; }

    public WorkPlan? Plan { get; init; }

    public required IReadOnlyList<LabourLine> Labour { get; init; }

    public required IReadOnlyList<PartLine> Parts { get; init; }

    public PartToReplace? Replacement { get; init; }

    public string? Reason { get; init; }

    public string? RequestedBy { get; init; }

    public required DateTimeOffset RequestedAt { get; init; }

    /// <summary>When the work was completed: the time the replacement's meter readings are asked for.</summary>
    public DateTimeOffset? CompletedAt { get; init; }

    public required bool Priceable { get; init; }

    public required decimal LabourHours { get; init; }

    [Sensitive(MaintenancePermissions.WorkOrderCostField)]
    public string? CostCurrency { get; init; }

    [Sensitive(MaintenancePermissions.WorkOrderCostField)]
    public decimal? LabourRate { get; init; }

    [Sensitive(MaintenancePermissions.WorkOrderCostField)]
    public decimal? LabourCost { get; init; }

    [Sensitive(MaintenancePermissions.WorkOrderCostField)]
    public decimal? PartsCost { get; init; }

    [Sensitive(MaintenancePermissions.WorkOrderCostField)]
    public decimal? ExternalCost { get; init; }

    [Sensitive(MaintenancePermissions.WorkOrderCostField)]
    public decimal? TotalCost { get; init; }

    /// <summary>What parts issued from stores to this work order cost, one amount for each currency: they are never added together.</summary>
    [Sensitive(MaintenancePermissions.WorkOrderCostField)]
    public IReadOnlyList<PartsIssued>? IssuedParts { get; init; }

    /// <summary>The first amount of <see cref="IssuedParts"/>, kept for those who read it before there was a list.</summary>
    [Sensitive(MaintenancePermissions.WorkOrderCostField)]
    public decimal? IssuedPartsCost { get; init; }

    [Sensitive(MaintenancePermissions.WorkOrderCostField)]
    public string? IssuedPartsCurrency { get; init; }

    public static WorkOrderResponse From(WorkOrder order, bool priceable)
    {
        ArgumentNullException.ThrowIfNull(order);
        return new()
        {
            Id = order.Id.Value,
            Version = RecordVersionHttp.ETag(order.Version),
            Number = order.Number,
            Status = Name(order.Status),
            Type = Name(order.Type),
            Priority = Name(order.Priority),
            AssetId = order.AssetId,
            AssetCode = order.AssetCode,
            SiteId = order.SiteId,
            Description = order.Description,
            DowntimeRequired = order.DowntimeRequired,
            MachineStopped = order.MachineStopped,
            Photos = order.Photos,
            Tasks = order.Tasks,
            Plan = order.Plan,
            Labour = order.Labour,
            Parts = order.Parts,
            Replacement = order.Replacement,
            Reason = order.Reason,
            RequestedBy = order.RequestedBy,
            RequestedAt = order.RequestedAt,
            CompletedAt = order.CompletedAt,
            Priceable = priceable,
            LabourHours = order.LabourHours,
            CostCurrency = order.Costs?.Currency,
            LabourRate = order.Costs?.LabourRate,
            LabourCost = order.LabourCost,
            PartsCost = order.Costs?.PartsCost,
            ExternalCost = order.Costs?.ExternalCost,
            TotalCost = order.TotalCost,
        };
    }

    /// <summary>The words of the API: lower case, <c>in_progress</c> for a state of two words.</summary>
    private static string Name<T>(T value) where T : struct, Enum =>
        string.Concat(value.ToString().Select((c, at) => char.IsUpper(c) && at > 0 ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));
}

/// <summary>The work orders not yet done, by age.</summary>
public sealed record WorkBacklogResponse(int Week, int Month, int Older);
