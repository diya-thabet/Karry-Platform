using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Integrity.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Integrity.Api;

/// <summary>The integrity dashboard under <c>/api/v1/integrity/dashboard</c> (US-P3-INT-01, ADR-0048).</summary>
internal static class DashboardEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/dashboard", ReadAsync)
            .RequirePermission(IntegrityPermissions.FlagsRead)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("ReadIntegrityDashboard");

    private static async Task<Results<Ok<Dashboard>, ProblemHttpResult>> ReadAsync(
        [AsParameters] DashboardQuery query, [FromServices] DashboardOperations dashboard, CancellationToken cancellationToken)
    {
        var report = await dashboard.ReportAsync(query, cancellationToken).ConfigureAwait(false);
        return report.IsSuccess ? TypedResults.Ok(report.Value) : report.Error.ToProblem();
    }
}
