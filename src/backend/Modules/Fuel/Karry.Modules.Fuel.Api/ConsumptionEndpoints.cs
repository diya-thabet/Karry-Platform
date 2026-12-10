using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Fuel.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Fuel.Api;

/// <summary>A machine's consumption between its refuels, with what each interval was compared with (US-P3-FUEL-06 and 07).</summary>
internal static class ConsumptionEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/machines/{assetId:guid}/consumption", ReadAsync)
            .RequirePermission(FuelPermissions.StoragesRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ReadFuelConsumption");

    private static async Task<Results<Ok<ConsumptionReport>, ProblemHttpResult>> ReadAsync(
        Guid assetId, [FromServices] ConsumptionOperations consumption, CancellationToken cancellationToken)
    {
        var report = await consumption.ReportAsync(assetId, cancellationToken).ConfigureAwait(false);
        return report.IsSuccess ? TypedResults.Ok(report.Value) : report.Error.ToProblem();
    }
}
