using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.Modules.Maintenance.Application;
using Karry.SharedKernel.Entitlements;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Maintenance.Api;

/// <summary>The replacements coming in the next 90 days (US-P4-ANA-02).</summary>
internal static class OutlookEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/replacement-outlook", ReadAsync)
            .RequirePermission(MaintenancePermissions.InstallationsRead)
            .RequiresFeature(Features.Maintenance)
            .WithName("GetReplacementOutlook");

    private static async Task<Ok<OutlookResponse>> ReadAsync(
        [FromQuery] string? assetType, [FromQuery] Guid? siteId, [FromServices] ReplacementOutlook outlook, CancellationToken cancellationToken)
    {
        var found = await outlook.OfAsync(new OutlookQuery(assetType, siteId), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new OutlookResponse(found.Today, [.. found.Replacements.Select(ReplacementOutlookItem.Of)], found.Undated));
    }
}

/// <summary>The replacements, soonest first; <see cref="Undated"/> parts have no date and are not listed.</summary>
public sealed record OutlookResponse(DateOnly Today, IReadOnlyList<ReplacementOutlookItem> Replacements, int Undated);

public sealed record ReplacementOutlookItem
{
    public required Guid InstallationId { get; init; }

    public required Guid AssetId { get; init; }

    public required string AssetCode { get; init; }

    public required string PartName { get; init; }

    public required string Position { get; init; }

    public required DateOnly Date { get; init; }

    public required bool Scheduled { get; init; }

    public Guid? WorkOrderId { get; init; }

    public DateOnly? OrderBy { get; init; }

    internal static ReplacementOutlookItem Of(Replacing r) => new()
    {
        InstallationId = r.Part.Id.Value,
        AssetId = r.Machine.AssetId,
        AssetCode = r.Machine.Code,
        PartName = r.Part.Part.PartName,
        Position = r.Part.Part.Position,
        Date = r.Date,
        Scheduled = r.Scheduled,
        WorkOrderId = r.WorkOrder,
        OrderBy = r.OrderBy,
    };
}
