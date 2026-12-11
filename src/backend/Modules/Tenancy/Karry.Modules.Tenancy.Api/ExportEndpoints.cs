using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Tenancy.Application;
using Karry.Modules.Tenancy.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Tenancy.Api;

/// <summary>
/// The company's data exports (US-P3-OPS-04, ADR-0050). The file is served here, to a person with the permission, never
/// by a link into the storage; asking for one needs a recent sign-in.
/// </summary>
internal static class ExportEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/exports", RequestAsync)
            .RequirePermission(TenancyPermissions.ExportRequest)
            .RequireRecentSignIn()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("RequestTenantExport");

        endpoints.MapGet("/exports", ListAsync)
            .RequirePermission(TenancyPermissions.ExportRequest)
            .WithName("ListTenantExports");

        endpoints.MapGet("/exports/{exportId:guid}/file", DownloadAsync)
            .RequirePermission(TenancyPermissions.ExportRequest)
            .Produces(StatusCodes.Status200OK, contentType: ExportArchive.ContentType)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("DownloadTenantExport");
    }

    private static async Task<Results<Accepted<TenantExportResponse>, ProblemHttpResult>> RequestAsync(
        [FromServices] TenantExports exports, TimeProvider clock, CancellationToken cancellationToken)
    {
        var result = await exports.RequestAsync(cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Accepted((string?)null, TenantExportResponse.From(result.Value, clock.GetUtcNow()))
            : result.Error.ToProblem();
    }

    private static async Task<Ok<IReadOnlyList<TenantExportResponse>>> ListAsync(
        [FromServices] TenantExports exports, TimeProvider clock, CancellationToken cancellationToken)
    {
        var recent = await exports.RecentAsync(cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        return TypedResults.Ok<IReadOnlyList<TenantExportResponse>>([.. recent.Select(e => TenantExportResponse.From(e, now))]);
    }

    private static async Task<Results<FileContentHttpResult, ProblemHttpResult>> DownloadAsync(
        Guid exportId, [FromServices] TenantExports exports, CancellationToken cancellationToken)
    {
        var result = await exports.DownloadAsync(exportId, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.File(result.Value, ExportArchive.ContentType, $"karry-export-{exportId:N}.zip")
            : result.Error.ToProblem();
    }
}

/// <summary>An export: <c>preparing</c>, <c>ready</c> (until <c>expiresAt</c>) or <c>expired</c>.</summary>
public sealed record TenantExportResponse
{
    public required Guid Id { get; init; }

    public required string Status { get; init; }

    public required DateTimeOffset RequestedAt { get; init; }

    public DateTimeOffset? ExpiresAt { get; init; }

    public long? Size { get; init; }

    public static TenantExportResponse From(TenantExport export, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(export);
        return new TenantExportResponse
        {
            Id = export.Id.Value,
            Status = export.ReadyAt is null ? "preparing" : export.IsDownloadable(now) ? "ready" : "expired",
            RequestedAt = export.RequestedAt,
            ExpiresAt = export.ExpiresAt,
            Size = export.Size,
        };
    }
}
