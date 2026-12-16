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

/// <summary>Availability, MTBF and MTTR (US-P4-ANA-02).</summary>
internal static class KpiEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/kpis", ReadAsync)
            .RequirePermission(MaintenancePermissions.InstallationsRead)
            .RequiresFeature(Features.Maintenance)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("GetMaintenanceKpis");

    private static async Task<Results<Ok<KpiResponse>, ProblemHttpResult>> ReadAsync(
        [AsParameters] KpiParameters query, [FromServices] KpiReport report, [FromServices] TimeProvider clock, CancellationToken cancellationToken)
    {
        var found = await report.OfTypeAsync(new KpiQuery(query.AssetType ?? "", query.SiteId, query.From, query.To), clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        return found.IsSuccess ? TypedResults.Ok(KpiResponse.Of(found.Value)) : found.Error.ToProblem();
    }
}

internal sealed record KpiParameters(
    [FromQuery(Name = "assetType")] string? AssetType, [FromQuery(Name = "siteId")] Guid? SiteId,
    [FromQuery(Name = "from")] DateTimeOffset? From, [FromQuery(Name = "to")] DateTimeOffset? To);

/// <summary>The figures of a set of machines; a type's are computed from the sums, never averaged (<c>kpi-1</c>).</summary>
public sealed record KpiResponse(string FormulaVersion, DateTimeOffset From, DateTimeOffset To, IReadOnlyList<MachineKpiResponse> Machines, KpiFigures Total)
{
    internal static KpiResponse Of(FleetKpis fleet) => new(
        Kpis.Version, fleet.From, fleet.To,
        [.. fleet.Machines.Select(m => new MachineKpiResponse(m.AssetId, m.AssetCode, m.SiteId, KpiFigures.From(m.Sums)))],
        KpiFigures.From(fleet.Total));
}

public sealed record MachineKpiResponse(Guid AssetId, string AssetCode, Guid? SiteId, KpiFigures Figures);

/// <summary>Availability in percent, times in hours; a figure that is not defined is absent, with why for the MTBF.</summary>
public sealed record KpiFigures
{
    public required decimal PeriodHours { get; init; }

    public required decimal PlannedHours { get; init; }

    public required decimal UnplannedHours { get; init; }

    public required int Failures { get; init; }

    public required decimal OperatingHours { get; init; }

    public decimal? Availability { get; init; }

    public decimal? Mttr { get; init; }

    public decimal? Mtbf { get; init; }

    /// <summary><c>no_failure</c> or <c>no_hours_meter</c>.</summary>
    public string? MtbfUnknown { get; init; }

    internal static KpiFigures From(KpiSums s) => new()
    {
        PeriodHours = Math.Round(s.PeriodHours, 2),
        PlannedHours = Math.Round(s.PlannedHours, 2),
        UnplannedHours = Math.Round(s.UnplannedHours, 2),
        Failures = s.Failures,
        OperatingHours = s.OperatingHours,
        Availability = s.Availability,
        Mttr = s.Mttr,
        Mtbf = s.Mtbf,
        MtbfUnknown = s.MtbfUnknown,
    };
}
