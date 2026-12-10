using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Integrity.Application;
using Karry.Modules.Integrity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Integrity.Api;

public sealed record LeaderboardResponse(IReadOnlyList<Leaderboard> Boards);

/// <summary>The integrity dashboard under <c>/api/v1/integrity/dashboard</c> (US-P3-INT-01, ADR-0048).</summary>
internal static class DashboardEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/dashboard", ReadAsync)
            .RequirePermission(IntegrityPermissions.FlagsRead)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("ReadIntegrityDashboard");
        endpoints.MapGet("/leaderboard", RankAsync)
            .RequirePermission(IntegrityPermissions.LeaderboardRead)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("ReadIntegrityLeaderboard");
    }

    private static async Task<Results<Ok<LeaderboardResponse>, ProblemHttpResult>> RankAsync(
        [FromQuery] int? days, [FromServices] RankingOperations rankings, CancellationToken cancellationToken)
    {
        var ranked = await rankings.RankAsync(days, cancellationToken).ConfigureAwait(false);
        return ranked.IsSuccess ? TypedResults.Ok(new LeaderboardResponse(ranked.Value)) : ranked.Error.ToProblem();
    }

    private static async Task<Results<Ok<Dashboard>, ProblemHttpResult>> ReadAsync(
        [AsParameters] DashboardQuery query, [FromServices] DashboardOperations dashboard, CancellationToken cancellationToken)
    {
        var report = await dashboard.ReportAsync(query, cancellationToken).ConfigureAwait(false);
        return report.IsSuccess ? TypedResults.Ok(report.Value) : report.Error.ToProblem();
    }
}
