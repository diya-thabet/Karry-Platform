using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Fuel.Application;
using Karry.Modules.Fuel.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Fuel.Api;

/// <summary>A storage's reconciliation for a period of site days (US-P3-FUEL-04 AC2, ADR-0046 §3).</summary>
internal static class ReconciliationEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/storages/{storageId:guid}/reconciliation", ReadAsync)
            .RequirePermission(FuelPermissions.StoragesRead)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ReadFuelReconciliation");

    private static async Task<Results<Ok<ReconciliationReport>, ProblemHttpResult>> ReadAsync([AsParameters] ReconciliationCall call, DateOnly? from = null, DateOnly? to = null)
    {
        if (from is null)
        {
            return ReconciliationOperations.PeriodInvalid.ToProblem();
        }

        var report = await call.Reconciliations.ReportAsync(call.Id, from.Value, to ?? from.Value, call.Context.RequestAborted).ConfigureAwait(false);
        return report.IsSuccess ? TypedResults.Ok(report.Value) : report.Error.ToProblem();
    }
}

/// <summary>A call about one storage's reconciliation.</summary>
internal sealed class ReconciliationCall
{
    [FromRoute]
    public Guid StorageId { get; set; }

    [FromServices]
    public ReconciliationOperations Reconciliations { get; set; } = null!;

    public HttpContext Context { get; set; } = null!;

    public StorageId Id => new(StorageId);
}
