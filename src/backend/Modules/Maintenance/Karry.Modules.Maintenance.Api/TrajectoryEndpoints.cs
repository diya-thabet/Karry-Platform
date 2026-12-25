using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Entitlements;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Maintenance.Api;

/// <summary>The wear chart of a fitted part (US-P4-ANA-01).</summary>
internal static class TrajectoryEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/components/{installationId:guid}/trajectory", ReadAsync)
            .RequirePermission(MaintenancePermissions.InstallationsRead)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetPartTrajectory");

    private static async Task<Results<Ok<TrajectoryResponse>, ProblemHttpResult>> ReadAsync(
        Guid installationId, [FromServices] PartTrajectories trajectories, CancellationToken cancellationToken)
    {
        var found = await trajectories.OfAsync(new InstallationId(installationId), cancellationToken).ConfigureAwait(false);
        return found.IsSuccess ? TypedResults.Ok(TrajectoryResponse.Of(found.Value)) : found.Error.ToProblem();
    }
}

/// <summary>
/// One rating of one part: what was used up over time, where the line is heading and when to order. The projection runs
/// from the last point to the rating on <see cref="ProjectedEnd"/>.
/// </summary>
public sealed record TrajectoryResponse
{
    public required Guid InstallationId { get; init; }

    public required string PartName { get; init; }

    public required string Position { get; init; }

    public required string Unit { get; init; }

    public required decimal Rating { get; init; }

    public required DateOnly Today { get; init; }

    public required IReadOnlyList<WearPointResponse> Points { get; init; }

    public DateOnly? ProjectedEnd { get; init; }

    /// <summary>Why there is no projection, or <c>overdue</c>.</summary>
    public string? Why { get; init; }

    public DateOnly? OrderBy { get; init; }

    public required string FormulaVersion { get; init; }

    internal static TrajectoryResponse Of(PartWear wear) => new()
    {
        InstallationId = wear.Part.Id.Value,
        PartName = wear.Part.Part.PartName,
        Position = wear.Part.Part.Position,
        Unit = wear.Charted.Input.Unit,
        Rating = wear.Charted.Input.Rating,
        Today = wear.Today,
        Points = [.. wear.History.Select(p => new WearPointResponse(p.Day, p.Used, p.Estimated))],
        ProjectedEnd = wear.Charted.Days is { } days && days < RemainingLife.FarthestDays ? wear.Today.AddDays(days) : null,
        Why = wear.Charted.Why,
        OrderBy = wear.OrderBy,
        FormulaVersion = wear.Remaining.FormulaVersion,
    };
}

public sealed record WearPointResponse(DateOnly Day, decimal Used, bool Estimated);
