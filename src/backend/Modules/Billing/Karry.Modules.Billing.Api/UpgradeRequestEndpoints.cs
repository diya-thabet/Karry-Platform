using System.Security.Claims;
using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Billing.Application;
using Karry.Modules.Billing.Domain;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Billing.Api;

/// <summary>Upgrade requests (US-P4-GRW-01 AC2): a company asks, platform operators see and close.</summary>
internal static class UpgradeRequestEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/upgrade-requests", MineAsync)
            .BillingAccess()
            .RequirePermission(BillingPermissions.UpgradeRequest)
            .WithName("ListUpgradeRequests");

        endpoints.MapPost("/upgrade-requests", AskAsync)
            .BillingAccess()
            .RequirePermission(BillingPermissions.UpgradeRequest)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RequestUpgrade");

        endpoints.MapGet("/upgrade-leads", LeadsAsync)
            .AllowWithoutTenant()
            .RequireAuthorization(KarryPolicies.PlatformOperator)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListUpgradeLeads");

        endpoints.MapPost("/tenants/{tenantId:guid}/upgrade-requests/{requestId:guid}/close", CloseAsync)
            .AllowWithoutTenant()
            .RequireAuthorization(KarryPolicies.PlatformOperator)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("CloseUpgradeRequest");
    }

    private static async Task<Ok<UpgradeRequestList>> MineAsync([FromServices] UpgradeRequests requests, CancellationToken cancellationToken) =>
        TypedResults.Ok(new UpgradeRequestList(
            [.. (await requests.ListAsync(cancellationToken).ConfigureAwait(false)).Select(UpgradeRequestResponse.Of)]));

    private static async Task<Results<Ok<UpgradeRequestResponse>, ProblemHttpResult>> AskAsync(
        RequestUpgrade request, ClaimsPrincipal caller, [FromServices] UpgradeRequests requests, CancellationToken cancellationToken)
    {
        var result = await requests.AskAsync(request, caller.FindFirst("sub")?.Value, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(UpgradeRequestResponse.Of(result.Value)) : result.Error.ToProblem();
    }

    /// <summary>Every company's open requests, oldest first. Each company is read in its own scope (row-level security).</summary>
    private static async Task<Ok<UpgradeLeadList>> LeadsAsync(
        [FromServices] ITenantDirectory directory, [FromServices] IServiceScopeFactory scopes, CancellationToken cancellationToken)
    {
        var leads = new List<UpgradeLead>();
        foreach (var tenant in await directory.ListAsync(cancellationToken).ConfigureAwait(false))
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(tenant);
            var open = (await scope.ServiceProvider.GetRequiredService<UpgradeRequests>().ListAsync(cancellationToken).ConfigureAwait(false))
                .Where(r => r.ClosedAt is null)
                .ToList();
            if (open.Count == 0)
            {
                continue;
            }

            var company = await directory.FindAsync(tenant, cancellationToken).ConfigureAwait(false);
            leads.AddRange(open.Select(r => new UpgradeLead(tenant.Value, company?.Name ?? string.Empty, UpgradeRequestResponse.Of(r))));
        }

        return TypedResults.Ok(new UpgradeLeadList([.. leads.OrderBy(l => l.Request.RequestedAt)]));
    }

    private static async Task<Results<Ok<UpgradeRequestResponse>, ProblemHttpResult>> CloseAsync(
        [AsParameters] LeadRoute route, ClaimsPrincipal caller, [FromServices] IServiceScopeFactory scopes, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(route.TenantId));
        var result = await scope.ServiceProvider.GetRequiredService<UpgradeRequests>()
            .CloseAsync(new UpgradeRequestId(route.RequestId), caller.FindFirst("sub")?.Value, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(UpgradeRequestResponse.Of(result.Value)) : result.Error.ToProblem();
    }
}

/// <summary>The company and the request a close names.</summary>
public sealed record LeadRoute(Guid TenantId, Guid RequestId);

public sealed record UpgradeRequestResponse(Guid Id, string Feature, DateTimeOffset RequestedAt, DateTimeOffset? ClosedAt)
{
    public static UpgradeRequestResponse Of(UpgradeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(request.Id.Value, request.Feature, request.RequestedAt, request.ClosedAt);
    }
}

public sealed record UpgradeRequestList(IReadOnlyList<UpgradeRequestResponse> Items);

public sealed record UpgradeLead(Guid TenantId, string Company, UpgradeRequestResponse Request);

public sealed record UpgradeLeadList(IReadOnlyList<UpgradeLead> Items);
