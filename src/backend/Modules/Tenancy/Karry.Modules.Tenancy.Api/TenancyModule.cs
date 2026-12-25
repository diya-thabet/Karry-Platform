using System.Security.Claims;
using FluentValidation;
using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Modules;
using Karry.BuildingBlocks.Storage;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Tenancy.Application;
using Karry.Modules.Tenancy.Domain;
using Karry.Modules.Tenancy.Infrastructure;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Karry.Modules.Tenancy.Api;

/// <summary>Tenant catalog, provisioning and company settings (US-P1-TEN-01, TEN-04). Routes under <c>/api/v1/tenancy</c>.</summary>
public sealed class TenancyModule : IModule
{
    public string Name => "tenancy";

    public IReadOnlyList<PermissionDefinition> Permissions => TenancyPermissions.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var connectionString = configuration.GetConnectionString("Karry");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            // Host without a database (some host tests): endpoints still map ([FromServices]) and fail only when called;
            // /health/ready reports the missing database.
            return;
        }

        services.TryAddSingleton(TimeProvider.System);
        services.AddTenancyInfrastructure(connectionString);
        services.AddObjectStore(configuration);
        services.AddScoped<TenantExports>();
        services.AddScoped<Feedbacks>();
        services.Configure<SupportOptions>(configuration.GetSection(SupportOptions.Section));
        services.AddScoped<ProvisionTenantHandler>();
        services.AddScoped<TenantOverview>();
        services.AddScoped<IValidator<ProvisionTenant>, ProvisionTenantValidator>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ExportEndpoints.Map(endpoints);
        FeedbackEndpoints.Map(endpoints);

        // Platform operators provision tenants: no tenant in their token; idempotent by key and by slug.
        endpoints.MapPost("/tenants", ProvisionAsync)
            .AllowWithoutTenant()
            .RequireAuthorization(KarryPolicies.PlatformOperator)
            .Validate<ProvisionTenant>()
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("ProvisionTenant");

        // The operator console's tenant list (US-P1-OPS-03 AC1, ADR-0029 §3): platform operators only; each tenant is
        // summarized under its own tenant context, so row-level security applies to every module's answer.
        endpoints.MapGet("/tenants", ListTenantsAsync)
            .AllowWithoutTenant()
            .RequireAuthorization(KarryPolicies.PlatformOperator)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListTenants");

        // The caller's own company (portal header). Tenant-scoped: the tenant comes from the token only.
        // Name, slug and branding of the caller's own company: every member needs it for the app header.
        endpoints.MapGet("/current", CurrentAsync)
            .AccountAccess()
            .AllowAnyTenantMember()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetCurrentTenant");

        // Login page branding before sign-in: name, colour and logo address. The Keycloak login page reads it from
        // another origin (deploy/keycloak/themes/karry): public data, CORS for any origin.
        endpoints.MapGet("/public/{slug}", BrandingAsync)
            .AllowAnonymous()
            .AllowWithoutTenant()
            .AllowPublicCrossOrigin()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetTenantBranding");

        endpoints.MapGet("/public/{slug}/logo", LogoAsync)
            .AllowAnonymous()
            .AllowWithoutTenant()
            .AllowPublicCrossOrigin()
            .Produces(StatusCodes.Status200OK, contentType: "image/png", additionalContentTypes: ["image/jpeg", "image/webp"])
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetTenantLogo");

        SettingsEndpoints.Map(endpoints);
    }

    private static async Task<Results<Created<ProvisionedTenantResponse>, Ok<ProvisionedTenantResponse>, ProblemHttpResult>> ProvisionAsync(
        ProvisionTenant request, ClaimsPrincipal caller, [AsParameters] ProvisionCall call, CancellationToken cancellationToken)
    {
        var result = await call.Handler.HandleAsync(request, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        var tenant = result.Value;
        var invitation = request.Admin is not { } admin
            ? null
            : await InviteFirstAdminAsync(
                new TenantId(tenant.Id), new FirstAdminToInvite(admin.FirstName, admin.LastName, admin.Email, caller.FindFirst("sub")?.Value), call.Scopes, cancellationToken).ConfigureAwait(false);
        var body = new ProvisionedTenantResponse(tenant.Id, tenant.Slug, tenant.Name, tenant.CreatedAt, invitation);
        return tenant.Created
            ? TypedResults.Created($"/api/v1/tenancy/tenants/{tenant.Id}", body)
            : TypedResults.Ok(body);
    }

    private static async Task<Ok<OperatorTenantListResponse>> ListTenantsAsync([FromServices] TenantOverview overview, CancellationToken cancellationToken)
    {
        var rows = await overview.ListAsync(cancellationToken).ConfigureAwait(false);
        var totals = rows
            .Where(r => r.Summary.Mrr is not null && r.Summary.MrrCurrency is not null)
            .GroupBy(r => r.Summary.MrrCurrency!, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new MrrTotalResponse(g.Key, g.Sum(r => r.Summary.Mrr!.Value)));
        return TypedResults.Ok(new OperatorTenantListResponse([.. rows.Select(OperatorTenantResponse.From)], [.. totals]));
    }

    /// <summary>
    /// In its own scope: the invitation works under the new tenant, while this request stays a platform request. The
    /// tenant exists whatever happens here; the operator repeats the (idempotent) provisioning to retry the invitation.
    /// </summary>
    private static async Task<AdminInvitationResponse> InviteFirstAdminAsync(
        TenantId tenant, FirstAdminToInvite admin, IServiceScopeFactory scopes, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<IFirstAdminInvitation>() is not { } invitations)
        {
            return new AdminInvitationResponse(Invited: false, Delivered: false, Error: "identity.unavailable");
        }

        var invited = await invitations.InviteAsync(tenant, admin, cancellationToken).ConfigureAwait(false);
        return invited.IsSuccess
            ? new AdminInvitationResponse(invited.Value.Invited, invited.Value.Delivered, Error: null)
            : new AdminInvitationResponse(Invited: false, Delivered: false, invited.Error.Code);
    }

    private static async Task<Results<Ok<TenantResponse>, ProblemHttpResult>> CurrentAsync(
        HttpResponse response, [FromServices] ITenantContext tenant, [FromServices] TenancyDbContext db, CancellationToken cancellationToken)
    {
        var id = tenant.Current ?? throw new InvalidOperationException("Tenant-scoped endpoint reached without a tenant.");
        var current = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, cancellationToken).ConfigureAwait(false);
        return current is null
            ? SharedKernel.Results.Error.NotFound("tenant.not_found", "The company of this account does not exist.").ToProblem()
            : TenantResponse.Answer(current, response);
    }

    private static async Task<IResult> LogoAsync(string slug, HttpContext context, [FromServices] TenancyDbContext db, CancellationToken cancellationToken)
    {
        var valid = TenantSlug.Create(slug);
        var tenant = valid.IsSuccess
            ? await db.Tenants.AsNoTracking().Where(t => t.Slug == valid.Value).Select(t => (TenantId?)t.Id)
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            : null;
        var logo = tenant is { } id
            ? await db.Logos.AsNoTracking().SingleOrDefaultAsync(l => l.TenantId == id.Value, cancellationToken).ConfigureAwait(false)
            : null;
        if (logo is null)
        {
            return SharedKernel.Results.Error.NotFound("tenant.logo_not_found", "This company has no logo.").ToProblem();
        }

        // Served as an image only: never sniffed into something else, no active content even if opened directly.
        context.Response.Headers.CacheControl = "public, max-age=300";
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        return TypedResults.File(logo.Content, logo.ContentType, entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{logo.Sha256}\""));
    }

    private static async Task<Results<Ok<TenantBrandingResponse>, ProblemHttpResult>> BrandingAsync(
        string slug, [FromServices] TenancyDbContext db, CancellationToken cancellationToken)
    {
        var valid = TenantSlug.Create(slug);
        var tenant = valid.IsSuccess
            ? await db.Tenants.AsNoTracking().SingleOrDefaultAsync(t => t.Slug == valid.Value, cancellationToken).ConfigureAwait(false)
            : null;
        return tenant is null
            ? SharedKernel.Results.Error.NotFound("tenant.not_found", "No company uses this address.").ToProblem()
            : TypedResults.Ok(new TenantBrandingResponse(tenant.Slug.Value, tenant.Name, tenant.PrimaryColour, TenantResponse.LogoAddress(tenant)));
    }
}

/// <summary>What the host gives the provisioning: its handler, and the scopes the invitation runs in.</summary>
internal readonly record struct ProvisionCall([property: FromServices] ProvisionTenantHandler Handler, [property: FromServices] IServiceScopeFactory Scopes);

/// <summary>The provisioned tenant; <c>AdminInvitation</c> is the outcome of the first administrator invitation when one was requested.</summary>
public sealed record ProvisionedTenantResponse(Guid Id, string Slug, string Name, DateTimeOffset CreatedAt, AdminInvitationResponse? AdminInvitation);

/// <summary><c>Invited</c> is false when the tenant already had an administrator, or on <c>Error</c>.</summary>
public sealed record AdminInvitationResponse(bool Invited, bool Delivered, string? Error);

/// <summary>
/// A tenant in the operator console (US-P1-OPS-03 AC1). <c>Status</c> is the subscription state (trial, active,
/// past_due, …); <c>Mrr</c> the monthly recurring revenue in <c>MrrCurrency</c> (zero when nothing is billed, null when
/// the plan has no price); counts are null when unknown. <c>Complete</c> false: a module failed for this tenant and its
/// columns are empty.
/// </summary>
public sealed record OperatorTenantResponse(
    Guid Id,
    string Slug,
    string Name,
    DateTimeOffset CreatedAt,
    string? PlanCode,
    int? PlanVersion,
    string? Status,
    DateTimeOffset? TrialEndsAt,
    decimal? Mrr,
    string? MrrCurrency,
    long? Sites,
    long? Assets,
    long? OfficeUsers,
    DateTimeOffset? LastActivity,
    bool Complete)
{
    public static OperatorTenantResponse From(TenantOverviewRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        long? Count(string metric) => row.Usage.TryGetValue(metric, out var value) ? value : null;
        var summary = row.Summary;
        return new(row.Tenant.Id.Value, row.Tenant.Slug.Value, row.Tenant.Name, row.Tenant.CreatedAt, summary.PlanCode, summary.PlanVersion,
            summary.SubscriptionStatus, summary.TrialEndsAt, summary.Mrr, summary.MrrCurrency,
            Count(SharedKernel.Entitlements.Metrics.Sites), Count(SharedKernel.Entitlements.Metrics.Assets), Count(SharedKernel.Entitlements.Metrics.OfficeUsers),
            summary.LastActivity, row.Complete);
    }
}

/// <summary>The MRR of all tenants priced in one currency.</summary>
public sealed record MrrTotalResponse(string Currency, decimal Amount);

/// <summary>Every tenant, by name, and the MRR totals by currency.</summary>
public sealed record OperatorTenantListResponse(IReadOnlyList<OperatorTenantResponse> Tenants, IReadOnlyList<MrrTotalResponse> Mrr);

/// <summary>Public sign-in branding: no data beyond what the sign-in page shows.</summary>
public sealed record TenantBrandingResponse(string Slug, string Name, string? PrimaryColour, string? LogoUrl);
