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

/// <summary>The parts fitted on a machine (US-P4-MNT-02 and 03).</summary>
internal static class InstallationEndpoints
{
    private const string OfMachine = "/assets/{assetId:guid}/components";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(OfMachine, ListAsync)
            .RequirePermission(MaintenancePermissions.InstallationsRead)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListFittedParts");

        endpoints.MapPost(OfMachine, InstallAsync)
            .RequirePermission(MaintenancePermissions.InstallationsManage)
            .RequiresFeature(Features.Maintenance)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("FitPart");

        endpoints.MapPost("/components/{installationId:guid}/removal", RemoveAsync)
            .RequirePermission(MaintenancePermissions.InstallationsManage)
            .RequiresFeature(Features.Maintenance)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RemovePart");
    }

    private static async Task<Results<Ok<FittedPartListResponse>, ProblemHttpResult>> ListAsync(
        Guid assetId, [FromServices] InstallationOperations operations, [FromServices] LifeForecaster forecaster, CancellationToken cancellationToken)
    {
        var result = await operations.ListAsync(assetId, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        var parts = result.Value;
        var remaining = await forecaster.OfAsync(assetId, parts, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new FittedPartListResponse(
            [.. parts.Installations.Select(i => FittedPartResponse.From(new PartOnMachine(i, parts.SiteId)) with { Remaining = remaining.GetValueOrDefault(i.Id) })],
            parts.Priceable));
    }

    private static async Task<Results<Created<FittedPartResponse>, ProblemHttpResult>> InstallAsync(
        Guid assetId, InstallInput request, [AsParameters] FittingServices services, CancellationToken cancellationToken)
    {
        var result = await services.Operations.InstallAsync(assetId, request, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        // A part fitted with little life left is told at once, not at the next night's run.
        await services.Alerts.AfterFittingAsync(assetId, cancellationToken).ConfigureAwait(false);
        return TypedResults.Created($"/api/v1/maintenance/assets/{assetId}/components", FittedPartResponse.From(result.Value));
    }

    private static async Task<Results<Ok<FittedPartResponse>, ProblemHttpResult>> RemoveAsync(
        Guid installationId, RemoveInput request, [FromServices] InstallationOperations operations, CancellationToken cancellationToken)
    {
        var result = await operations.RemoveAsync(new InstallationId(installationId), request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(FittedPartResponse.From(result.Value)) : result.Error.ToProblem();
    }
}

/// <summary>What fitting a part needs: the operation, and the look for an alert that follows it.</summary>
internal sealed record FittingServices([FromServices] InstallationOperations Operations, [FromServices] FittingAlert Alerts);

/// <summary><c>Priceable</c>: the caller may enter what a part cost on this machine's site.</summary>
public sealed record FittedPartListResponse(IReadOnlyList<FittedPartResponse> Items, bool Priceable);

/// <summary>A part on a machine. <c>CostAmount</c> and <c>CostCurrency</c> are the sensitive field <c>maintenance.installations.cost</c>, masked by site.</summary>
public sealed record FittedPartResponse : ISiteScoped
{
    public required Guid Id { get; init; }

    public required FittedPart Part { get; init; }

    [Sensitive(MaintenancePermissions.CostField)]
    public decimal? CostAmount { get; init; }

    [Sensitive(MaintenancePermissions.CostField)]
    public string? CostCurrency { get; init; }

    public Removal? Removal { get; init; }

    /// <summary>How long the part has left, on the list of a machine's parts, while it is on.</summary>
    public RemainingLife? Remaining { get; init; }

    public Guid? SiteId { get; init; }

    public static FittedPartResponse From(PartOnMachine fitted)
    {
        ArgumentNullException.ThrowIfNull(fitted);
        var (installation, siteId) = fitted;

        return new()
        {
            Id = installation.Id.Value,
            Part = installation.Part,
            CostAmount = installation.Cost?.Amount,
            CostCurrency = installation.Cost?.Currency,
            Removal = installation.Removal,
            SiteId = siteId,
        };
    }
}
