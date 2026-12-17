using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Maintenance.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Maintenance.Api;

/// <summary>The upgrade preview (US-P4-GRW-01): the one maintenance route a plan without maintenance may call.</summary>
internal static class PreviewEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/preview", ReadAsync)
            .RequirePermission(MaintenancePermissions.InstallationsRead)
            .WithName("GetMaintenancePreview");

    private static async Task<Ok<MaintenancePreviewResponse>> ReadAsync([FromServices] MaintenancePreview preview, CancellationToken cancellationToken)
    {
        var found = await preview.ReadAsync(cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new MaintenancePreviewResponse(found.Machines, found.OperatingHours, found.Since));
    }
}

/// <summary>The machines in service and their verified operating hours since the first of the month.</summary>
public sealed record MaintenancePreviewResponse(long Machines, decimal OperatingHours, DateOnly Since);
