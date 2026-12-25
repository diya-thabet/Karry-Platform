using System.Diagnostics;
using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Observability;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Karry.BuildingBlocks.Tenancy;

/// <summary>Endpoint metadata: the endpoint works on one tenant's data (default for every module endpoint).</summary>
public sealed class TenantRequired;

/// <summary>Endpoint metadata: the endpoint works without a tenant (platform operator, public branding lookup).</summary>
public sealed class AllowWithoutTenant;

/// <summary>
/// Resolves the tenant of a request from the <b>validated</b> access token (claim <c>tenant_id</c>) and puts it into
/// the scoped <see cref="ITenantContext"/> (US-P1-TEN-02 AC2). For an endpoint that requires a tenant, a missing or
/// invalid claim rejects the request here, <b>before any query runs</b> (TC-P1-TEN-003). Runs after authentication
/// and authorization, so an anonymous caller already got 401.
/// </summary>
public sealed class TenantResolutionMiddleware(RequestDelegate next)
{
    public const string TenantClaim = "tenant_id";

    public const string UnauthenticatedCode = "auth.unauthenticated";

    public const string RevokedCode = "auth.revoked";

    public const string SupportSessionInvalidCode = "support.session_invalid";

    public const string SupportReadOnlyCode = "support.read_only";

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (TryReadTenant(context, out var tenant))
        {
            if (await AnsweredForTenantAsync(context, tenant).ConfigureAwait(false))
            {
                return;
            }
        }
        else if (RequiresTenant(context.GetEndpoint()))
        {
            await WithoutTenantAsync(context).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    }

    private static bool RequiresTenant(Endpoint? endpoint) =>
        endpoint?.Metadata.GetMetadata<TenantRequired>() is not null && endpoint.Metadata.GetMetadata<AllowWithoutTenant>() is null;

    /// <summary>
    /// Sets the token's tenant for the request; true when the request was answered instead: a token of tenant A used on
    /// tenant B's address (stolen session, misrouted link), or a deactivated user's token, which stays cryptographically
    /// valid until it expires (TC-P1-IAM-007).
    /// </summary>
    private static async Task<bool> AnsweredForTenantAsync(HttpContext context, TenantId tenant)
    {
        if (await HostMismatchAsync(context, tenant).ConfigureAwait(false))
        {
            return true;
        }

        UseTenant(context, tenant);
        if (!await RevokedAsync(context, tenant).ConfigureAwait(false))
        {
            return false;
        }

        await Unauthenticated("This account has been deactivated.", RevokedCode).ExecuteAsync(context).ConfigureAwait(false);
        return true;
    }

    private static async Task<bool> RevokedAsync(HttpContext context, TenantId tenant)
    {
        if (context.RequestServices.GetService<IAccessRevocation>() is not { } revocation)
        {
            return false;
        }

        return context.User.FindFirst("sub")?.Value is { Length: > 0 } subject
            && await revocation.IsRevokedAsync(tenant, subject, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>A tenant endpoint without a tenant in the token: a support session, or refused (fail closed).</summary>
    private Task WithoutTenantAsync(HttpContext context)
    {
        if (context.Request.Headers.ContainsKey(SupportSessionHeader.Name))
        {
            return SupportAsync(context);
        }

        // Normally authorization already answered 401 for anonymous callers; this is the fail-closed backstop.
        var result = context.User.Identity?.IsAuthenticated == true
            ? Error.Forbidden("tenant.missing", "The access token does not name a tenant.").ToProblem()
            : Unauthenticated("Authentication is required.", UnauthenticatedCode);
        return result.ExecuteAsync(context);
    }

    /// <summary>
    /// A platform operator's call in a support session (ADR-0029 §4): the header names the tenant and the session; the
    /// session must be the operator's own, not ended and within its hour, looked up under that tenant. Only reads pass
    /// (403 <c>support.read_only</c> otherwise), and every request, refused or not, is recorded in the tenant's ledger.
    /// </summary>
    private async Task SupportAsync(HttpContext context)
    {
        var subject = context.User.FindFirst("sub")?.Value;
        var operatorCall = IsOperator(context.User, subject);
        if (operatorCall && !KarryPolicies.HasSecondFactor(context.User))
        {
            await KarryPolicies.MfaRequired().ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        if (!operatorCall || SupportRequestOf(context, subject!) is not { } request)
        {
            await SupportRefused().ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        if (await HostMismatchAsync(context, request.Tenant).ConfigureAwait(false))
        {
            return;
        }

        UseTenant(context, request.Tenant);
        if (!await request.Sessions.IsActiveAsync(request.SessionId, request.Subject, context.RequestAborted).ConfigureAwait(false))
        {
            await SupportRefused().ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        context.RequestServices.GetRequiredService<SupportCallContext>().Set(new SupportCaller(request.Tenant, request.SessionId, request.Subject));
        await ServeRecordedAsync(context, request).ConfigureAwait(false);
    }

    /// <summary>A support session request: the tenant and session the header names, the sessions, and the operator.</summary>
    private sealed record SupportRequest(TenantId Tenant, Guid SessionId, ISupportSessionAccess Sessions, string Subject);

    private static SupportRequest? SupportRequestOf(HttpContext context, string subject)
    {
        if (SupportSessionHeader.Parse(context.Request.Headers[SupportSessionHeader.Name]) is not { } named)
        {
            return null;
        }

        return context.RequestServices.GetService<ISupportSessionAccess>() is { } sessions
            ? new SupportRequest(named.Tenant, named.SessionId, sessions, subject)
            : null;
    }

    /// <summary>An authenticated platform operator, with a subject.</summary>
    private static bool IsOperator(System.Security.Claims.ClaimsPrincipal user, string? subject)
    {
        if (user.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        return user.HasClaim(KarryPolicies.PlatformRoleClaim, KarryPolicies.OperatorRole) && !string.IsNullOrEmpty(subject);
    }

    /// <summary>Only reads are served; whatever the outcome, the request is recorded in the tenant's ledger after the response.</summary>
    private async Task ServeRecordedAsync(HttpContext context, SupportRequest request)
    {
        var path = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? context.Request.Path.Value ?? string.Empty;
        try
        {
            if (IsRead(context.Request.Method))
            {
                await next(context).ConfigureAwait(false);
            }
            else
            {
                await Error.Forbidden(SupportReadOnlyCode, "Karry support can only look: ask the company to make this change.")
                    .ToProblem().ExecuteAsync(context).ConfigureAwait(false);
            }
        }
        catch
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError; // recorded as failed, then rethrown
            throw;
        }
        finally
        {
            // After the response: the outcome is known. CancellationToken.None: a client that hung up was still served.
            var made = new RecordedSupportRequest(request.Tenant, request.SessionId) { Method = context.Request.Method, Path = path, Status = context.Response.StatusCode };
            await request.Sessions.RecordRequestAsync(made, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static bool IsRead(string method) => HttpMethods.IsGet(method) || HttpMethods.IsHead(method);

    /// <summary>The request's address belongs to another company than <paramref name="tenant"/>: answered 403 here.</summary>
    private static async Task<bool> HostMismatchAsync(HttpContext context, TenantId tenant)
    {
        if (await HostTenantAsync(context).ConfigureAwait(false) is not { } hostTenant || hostTenant == tenant)
        {
            return false;
        }

        await Error.Forbidden("tenant.host_mismatch", "This account does not belong to this company's address.")
            .ToProblem().ExecuteAsync(context).ConfigureAwait(false);
        return true;
    }

    private static void UseTenant(HttpContext context, TenantId tenant)
    {
        context.RequestServices.GetRequiredService<ITenantContext>().Set(tenant);
        Activity.Current?.SetTag(TelemetryAttributes.TenantId, tenant.ToString());
    }

    private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult SupportRefused() =>
        Error.Forbidden(SupportSessionInvalidCode, "This support session is not yours, has ended or does not exist.").ToProblem();

    /// <summary>
    /// The tenant named by the request address (<c>&lt;slug&gt;.&lt;BaseDomain&gt;</c>), or null when the address is not a
    /// tenant address (other domain, platform name such as <c>api</c>, several labels). A well-formed address of no
    /// company resolves to an impossible tenant, so every token is refused there.
    /// </summary>
    private static async Task<TenantId?> HostTenantAsync(HttpContext context)
    {
        var baseDomain = context.RequestServices.GetService<IOptions<TenancyOptions>>()?.Value.BaseDomain;
        var lookup = context.RequestServices.GetService<ITenantSlugLookup>();
        var host = context.Request.Host.Host;
        if (string.IsNullOrWhiteSpace(baseDomain) || lookup is null)
        {
            return null;
        }

        if (!host.EndsWith("." + baseDomain, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var label = host[..^(baseDomain.Length + 1)];
        if (label.Contains('.', StringComparison.Ordinal))
        {
            return null;
        }

        var resolution = await lookup.ResolveAsync(label.ToLowerInvariant(), context.RequestAborted).ConfigureAwait(false);
        return resolution.IsTenantAddress ? resolution.Tenant ?? new TenantId(Guid.Empty) : null;
    }

    private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult Unauthenticated(string title, string code) =>
        TypedResults.Problem(
            title: title,
            statusCode: StatusCodes.Status401Unauthorized,
            type: ProblemTypes.For(code).ToString(),
            extensions: new Dictionary<string, object?> { ["code"] = code });

    private static bool TryReadTenant(HttpContext context, out TenantId tenant)
    {
        tenant = default;
        if (context.User.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        var claims = context.User.FindAll(TenantClaim).ToList();
        // Exactly one well-formed, non-empty UUID: a token naming two tenants is refused, not resolved to the first.
        if (claims.Count != 1 || !Guid.TryParseExact(claims[0].Value, "D", out var value))
        {
            return false;
        }

        if (value == Guid.Empty)
        {
            return false;
        }

        tenant = new TenantId(value);
        return true;
    }
}
