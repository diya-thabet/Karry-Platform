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

/// <summary>The procurement alerts and the maintenance settings (US-P4-MNT-12).</summary>
internal static class AlertEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/alerts", ListAsync)
            .RequirePermission(MaintenancePermissions.AlertsRead)
            .RequiresFeature(Features.Maintenance)
            .WithName("ListProcurementAlerts");

        endpoints.MapGet("/alerts/purchase-request", PurchaseRequestAsync)
            .RequirePermission(MaintenancePermissions.AlertsRead)
            .RequiresFeature(Features.Maintenance)
            .Produces(StatusCodes.Status200OK, contentType: XlsxContentType)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ExportPurchaseRequest");

        endpoints.MapPost("/alerts/{alertId:guid}/actions", ActAsync)
            .RequirePermission(MaintenancePermissions.AlertsManage)
            .RequiresFeature(Features.Maintenance)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ActOnProcurementAlert");

        endpoints.MapPut("/alerts/{alertId:guid}/stock", StockAsync)
            .RequirePermission(MaintenancePermissions.AlertsManage)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("MarkProcurementAlertInStock");

        endpoints.MapGet("/settings", SettingsAsync)
            .RequirePermission(MaintenancePermissions.AlertsRead)
            .RequiresFeature(Features.Maintenance)
            .WithName("GetMaintenanceSettings");

        endpoints.MapPut("/settings", SaveSettingsAsync)
            .RequirePermission(MaintenancePermissions.SettingsManage)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SaveMaintenanceSettings");
    }

    private const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary><c>alertId</c>, once per chosen alert; <c>language</c> of the headings: <c>fr</c> (the default) or <c>en</c>.</summary>
    private static async Task<IResult> PurchaseRequestAsync(
        [AsParameters] PurchaseRequestQuery query, [FromServices] PurchaseRequests requests, [FromServices] IPurchaseWorkbook workbook,
        CancellationToken cancellationToken)
    {
        var lines = await requests.LinesAsync(query.AlertId ?? [], cancellationToken).ConfigureAwait(false);
        return lines.IsSuccess
            ? TypedResults.File(workbook.Write(lines.Value, query.Language), XlsxContentType, "purchase-request.xlsx")
            : lines.Error.ToProblem();
    }

    private static async Task<Ok<AlertListResponse>> ListAsync(
        [FromQuery] bool? includeFinished, [FromServices] AlertOperations operations, CancellationToken cancellationToken)
    {
        var alerts = await operations.ListAsync(includeFinished ?? false, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new AlertListResponse([.. alerts.Select(AlertResponse.From)]));
    }

    private static async Task<Results<Ok<AlertResponse>, ProblemHttpResult>> ActAsync(
        Guid alertId, AlertActionInput request, [FromServices] AlertOperations operations, CancellationToken cancellationToken)
    {
        var result = await operations.ActAsync(new ProcurementAlertId(alertId), request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(AlertResponse.From(result.Value)) : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<AlertResponse>, ProblemHttpResult>> StockAsync(
        Guid alertId, AlertStockInput request, [FromServices] AlertOperations operations, CancellationToken cancellationToken)
    {
        var result = await operations.StockAsync(new ProcurementAlertId(alertId), request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(AlertResponse.From(result.Value)) : result.Error.ToProblem();
    }

    private static async Task<Ok<MaintenanceSettingsResponse>> SettingsAsync([FromServices] AlertOperations operations, CancellationToken cancellationToken) =>
        TypedResults.Ok(new MaintenanceSettingsResponse(await operations.BufferDaysAsync(cancellationToken).ConfigureAwait(false)));

    private static async Task<Results<Ok<MaintenanceSettingsResponse>, ProblemHttpResult>> SaveSettingsAsync(
        MaintenanceSettingsInput request, [FromServices] AlertOperations operations, CancellationToken cancellationToken)
    {
        var result = await operations.SaveSettingsAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new MaintenanceSettingsResponse(result.Value)) : result.Error.ToProblem();
    }
}

internal sealed record PurchaseRequestQuery([FromQuery(Name = "alertId")] Guid[]? AlertId, [FromQuery(Name = "language")] string? Language);

public sealed record AlertListResponse(IReadOnlyList<AlertResponse> Items);

public sealed record MaintenanceSettingsResponse(int BufferDays);

public sealed record AlertResponse
{
    public required Guid Id { get; init; }

    public required string Status { get; init; }

    public required AlertFigures Figures { get; init; }

    public string? OrderReference { get; init; }

    public string? DismissReason { get; init; }

    public required bool InStock { get; init; }

    public required DateTimeOffset RaisedAt { get; init; }

    public static AlertResponse From(ProcurementAlert alert)
    {
        ArgumentNullException.ThrowIfNull(alert);
        return new()
        {
            Id = alert.Id.Value,
            Status = alert.Status.ToString().ToLowerInvariant(),
            Figures = alert.Figures,
            OrderReference = alert.OrderReference,
            DismissReason = alert.DismissReason,
            InStock = alert.InStock,
            RaisedAt = alert.RaisedAt,
        };
    }
}
