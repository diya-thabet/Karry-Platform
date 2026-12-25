using System.Security.Claims;
using FluentValidation;
using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Modules;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Billing.Application;
using Karry.Modules.Billing.Domain;
using Karry.Modules.Billing.Infrastructure;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Karry.Modules.Billing.Api;

/// <summary>
/// Plans, subscriptions, entitlements and usage (US-P1-BIL-01 … 05, ADR-0023). Routes under <c>/api/v1/billing</c>.
/// The plan catalogue is platform data, managed by platform operators.
/// </summary>
public sealed class BillingModule : IModule
{
    public string Name => "billing";

    public IReadOnlyList<PermissionDefinition> Permissions => BillingPermissions.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var connectionString = configuration.GetConnectionString("Karry");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            // Host without a database (some host tests): endpoints still map ([FromServices]) and fail only when called.
            return;
        }

        services.TryAddSingleton(TimeProvider.System);
        services.AddBillingInfrastructure(connectionString);
        services.AddScoped<PublishPlanHandler>();
        services.AddScoped<IValidator<PublishPlan>, PublishPlanValidator>();
        services.AddScoped<IValidator<ChangeSubscription>, ChangeSubscriptionValidator>();
        services.AddScoped<IValidator<RecordInvoice>, RecordInvoiceValidator>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        // The plan catalogue (US-P1-BIL-01): platform operators only, no tenant in their token.
        endpoints.MapGet("/plans", ListPlansAsync)
            .AllowWithoutTenant()
            .RequireAuthorization(KarryPolicies.PlatformOperator)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListPlans");

        endpoints.MapGet("/plans/{code}", PlanVersionsAsync)
            .AllowWithoutTenant()
            .RequireAuthorization(KarryPolicies.PlatformOperator)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetPlanVersions");

        // Publishes the next version of a plan (or a new plan); existing subscriptions keep theirs (AC2).
        endpoints.MapPost("/plans", PublishPlanAsync)
            .AllowWithoutTenant()
            .RequireAuthorization(KarryPolicies.PlatformOperator)
            .Validate<PublishPlan>()
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("PublishPlan");

        // A tenant's subscription and invoices, managed by operators until the billing provider (US-P1-BIL-02).
        // The work runs in the tenant's own unit of work, so each change is in that tenant's ledger.
        var tenants = endpoints.MapGroup("/tenants/{tenantId:guid}")
            .AllowWithoutTenant()
            .RequireAuthorization(KarryPolicies.PlatformOperator)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        tenants.MapGet("/subscription", OperatorSubscriptionAsync).WithName("GetTenantSubscription");

        tenants.MapPut("/subscription", ChangeSubscriptionAsync)
            .Validate<ChangeSubscription>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("ChangeTenantSubscription");

        tenants.MapPost("/subscription/actions", ActOnSubscriptionAsync)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("ActOnTenantSubscription");

        tenants.MapGet("/invoices", OperatorInvoicesAsync).WithName("ListTenantInvoices");

        tenants.MapPost("/invoices", RecordInvoiceAsync)
            .Validate<RecordInvoice>()
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RecordTenantInvoice");

        tenants.MapPost("/invoices/{invoiceId:guid}/payment", PayInvoiceAsync)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("PayTenantInvoice");

        MapCompany(endpoints);
        UpgradeRequestEndpoints.Map(endpoints);
    }

    /// <summary>What a company reads about its own plan.</summary>
    private static void MapCompany(IEndpointRouteBuilder endpoints)
    {
        // What the caller's company may use: every member's app needs it to show or lock features (US-P1-BIL-03 AC2).
        // Plan code, state and feature codes only; the API enforces them on every call.
        endpoints.MapGet("/entitlements", EntitlementsAsync)
            .BillingAccess()
            .AllowAnyTenantMember()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("GetCurrentEntitlements");

        // The company's own subscription and invoices, read-only ("Plan & usage").
        endpoints.MapGet("/subscription", CurrentSubscriptionAsync)
            .BillingAccess()
            .RequirePermission(BillingPermissions.SubscriptionRead)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetCurrentSubscription");

        endpoints.MapGet("/invoices", CurrentInvoicesAsync)
            .BillingAccess()
            .RequirePermission(BillingPermissions.SubscriptionRead)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListCurrentInvoices");

        // Live usage against the plan's limits, for "Plan & usage" and the over-limit banner (US-P1-BIL-04 AC2, AC3).
        endpoints.MapGet("/usage", CurrentUsageAsync)
            .BillingAccess()
            .RequirePermission(BillingPermissions.SubscriptionRead)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("GetCurrentUsage");
    }

    private static async Task<Ok<UsageResponse>> CurrentUsageAsync(
        [FromServices] UsageMeter meter, [FromServices] IUsageStore snapshots, CancellationToken cancellationToken)
    {
        var lines = await meter.CurrentAsync(cancellationToken).ConfigureAwait(false);
        var day = await snapshots.LatestDayAsync(cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new UsageResponse([.. lines.Select(l => new UsageLineResponse(l.Metric, l.Usage, l.Limit, l.Ceiling, l.State))], day));
    }

    private static async Task<Ok<EntitlementsResponse>> EntitlementsAsync(
        [FromServices] ITenantContext tenant, [FromServices] BuildingBlocks.Entitlements.IEntitlementResolver resolver, CancellationToken cancellationToken)
    {
        var id = tenant.Current ?? throw new InvalidOperationException("Tenant-scoped endpoint reached without a tenant.");
        return TypedResults.Ok((await resolver.ResolveAsync(id, cancellationToken).ConfigureAwait(false)).ToResponse());
    }

    private static async Task<Results<Ok<SubscriptionResponse>, ProblemHttpResult>> CurrentSubscriptionAsync(
        [FromServices] SubscriptionOperations operations, CancellationToken cancellationToken) =>
        await operations.CurrentAsync(cancellationToken).ConfigureAwait(false) is { } subscription
            ? TypedResults.Ok(subscription.ToResponse())
            : SubscriptionOperations.NotFound.ToProblem();

    private static async Task<Ok<InvoiceListResponse>> CurrentInvoicesAsync([FromServices] SubscriptionOperations operations, CancellationToken cancellationToken) =>
        TypedResults.Ok(InvoiceListResponse.Of(await operations.InvoicesAsync(cancellationToken).ConfigureAwait(false)));

    private static Task<Results<Ok<SubscriptionResponse>, ProblemHttpResult>> OperatorSubscriptionAsync(
        Guid tenantId, [AsParameters] OperatorCall call) =>
        InTenantAsync(call, tenantId, async operations => await operations.CurrentAsync(call.Aborted).ConfigureAwait(false) is { } subscription
            ? Result.Success(subscription)
            : SubscriptionOperations.NotFound, Tagged(call));

    /// <summary><c>If-Match</c>: the <c>ETag</c> (or <c>version</c>) the operator's form was filled from; newer terms or state are a 409 (H-C1).</summary>
    private static async Task<Results<Ok<SubscriptionResponse>, ProblemHttpResult>> ChangeSubscriptionAsync(
        Guid tenantId, ChangeSubscription request, [FromHeader(Name = "If-Match")] string? ifMatch, [AsParameters] OperatorCall call)
    {
        var expected = RecordVersionHttp.Expected(ifMatch);
        return expected.IsSuccess
            ? await InTenantAsync(call, tenantId, operations => operations.ChangeAsync(request, call.Actor, call.Aborted, expected.Value), Tagged(call))
                .ConfigureAwait(false)
            : expected.Error.ToProblem();
    }

    private static Task<Results<Ok<SubscriptionResponse>, ProblemHttpResult>> ActOnSubscriptionAsync(
        Guid tenantId, SubscriptionAction request, [AsParameters] OperatorCall call) =>
        InTenantAsync(call, tenantId, operations => operations.ActAsync(request, call.Actor, call.Aborted), Tagged(call));

    /// <summary>The subscription as an answer, with its version as <c>ETag</c>.</summary>
    private static Func<Subscription, SubscriptionResponse> Tagged(OperatorCall call) => subscription =>
    {
        call.Context.Response.SetETag(subscription.Version);
        return subscription.ToResponse();
    };

    private static Task<Results<Ok<InvoiceListResponse>, ProblemHttpResult>> OperatorInvoicesAsync(
        Guid tenantId, [AsParameters] OperatorCall call) =>
        InTenantAsync(call, tenantId, async operations => Result.Success(await operations.InvoicesAsync(call.Aborted).ConfigureAwait(false)), InvoiceListResponse.Of);

    private static Task<Results<Ok<InvoiceResponse>, ProblemHttpResult>> RecordInvoiceAsync(
        Guid tenantId, RecordInvoice request, [AsParameters] OperatorCall call) =>
        InTenantAsync(call, tenantId, operations => operations.RecordInvoiceAsync(request, call.Actor, call.Aborted), BillingResponses.ToResponse);

    private static Task<Results<Ok<InvoiceResponse>, ProblemHttpResult>> PayInvoiceAsync(
        Guid tenantId, Guid invoiceId, PayInvoice request, [AsParameters] OperatorCall call) =>
        InTenantAsync(call, tenantId, operations => operations.PayInvoiceAsync(new InvoiceId(invoiceId), request, call.Actor, call.Aborted), BillingResponses.ToResponse);

    /// <summary>
    /// An operator request for one tenant, in its own scope: the work runs as that tenant (RLS, query filter, its
    /// ledger) while the request itself stays a platform request (its idempotency record has no tenant). An unknown
    /// tenant is 404.
    /// </summary>
    private static async Task<Results<Ok<TResponse>, ProblemHttpResult>> InTenantAsync<TValue, TResponse>(OperatorCall call, Guid tenantId,
        Func<SubscriptionOperations, Task<Result<TValue>>> work, Func<TValue, TResponse> respond)
    {
        await using var scope = call.Scopes.CreateAsyncScope();
        var tenant = new TenantId(tenantId);
        if (tenantId == Guid.Empty
            || await scope.ServiceProvider.GetRequiredService<ITenantDirectory>().FindAsync(tenant, call.Aborted).ConfigureAwait(false) is null)
        {
            return Error.NotFound("billing.tenant_not_found", "No company has this ID.").ToProblem();
        }

        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(tenant);
        var result = await work(scope.ServiceProvider.GetRequiredService<SubscriptionOperations>()).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(respond(result.Value)) : result.Error.ToProblem();
    }

    private static async Task<Ok<PlanListResponse>> ListPlansAsync([FromServices] IPlanStore plans, CancellationToken cancellationToken)
    {
        var latest = await plans.LatestAsync(cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new PlanListResponse([.. latest.Select(BillingResponses.ToResponse)]));
    }

    private static async Task<Results<Ok<PlanListResponse>, ProblemHttpResult>> PlanVersionsAsync(
        string code, [FromServices] IPlanStore plans, CancellationToken cancellationToken)
    {
        var versions = await plans.VersionsAsync(code, cancellationToken).ConfigureAwait(false);
        return versions.Count == 0
            ? Error.NotFound("billing.plan_not_found", "No plan has this code.").ToProblem()
            : TypedResults.Ok(new PlanListResponse([.. versions.Select(BillingResponses.ToResponse)]));
    }

    private static async Task<Results<Created<PlanResponse>, ProblemHttpResult>> PublishPlanAsync(
        PublishPlan request, ClaimsPrincipal caller, [FromServices] PublishPlanHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(request, caller.FindFirst("sub")?.Value, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/billing/plans/{result.Value.Code}", result.Value.ToResponse())
            : result.Error.ToProblem();
    }
}

/// <summary>What the host gives an operator's handler on one company: the request (its caller, answer and cancellation) and scopes.</summary>
internal readonly record struct OperatorCall(HttpContext Context, [property: FromServices] IServiceScopeFactory Scopes)
{
    public string? Actor => Context.User.FindFirst("sub")?.Value;

    public CancellationToken Aborted => Context.RequestAborted;
}
