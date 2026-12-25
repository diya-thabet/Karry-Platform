using System.Globalization;
using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Devices;
using Karry.BuildingBlocks.Tenancy;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Karry.BuildingBlocks.Authorization;

/// <summary>
/// Permission check of every tenant endpoint (US-P1-IAM-05/06, ADR-0022). Runs after tenant resolution, before
/// idempotency and the endpoint. An endpoint that declares neither <see cref="PermissionRequirement"/> nor
/// <see cref="AnyTenantMember"/> is refused (fail closed): forgetting the declaration can never open an endpoint.
/// Resolves the caller's access once and stores it in <see cref="ICallerAccess"/> for scope filters and masking.
/// </summary>
public sealed partial class PermissionMiddleware(RequestDelegate next, ILogger<PermissionMiddleware> logger)
{
    public const string ForbiddenCode = "auth.forbidden";

    public const string UndeclaredCode = "auth.permission_undeclared";

    public const string StepUpCode = "auth.step_up_required";

    public const string AuthTimeClaim = "auth_time";

    public const string RevokedDeviceCode = "devices.revoked";

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var refusal = context.GetEndpoint() is { } endpoint && ActsForACompany(endpoint) ? await RefusalAsync(context, endpoint).ConfigureAwait(false) : null;
        await (refusal is null ? next(context) : refusal.ExecuteAsync(context)).ConfigureAwait(false);
    }

    private static bool ActsForACompany(Endpoint endpoint) =>
        endpoint.Metadata.GetMetadata<TenantRequired>() is not null && endpoint.Metadata.GetMetadata<AllowWithoutTenant>() is null;

    /// <summary>Why the caller may not use the endpoint; null when they may.</summary>
    private async Task<ProblemHttpResult?> RefusalAsync(HttpContext context, Endpoint endpoint)
    {
        // Tablets hold no roles: a device endpoint needs an enrolled device, and an active one unless it quarantines.
        if (endpoint.Metadata.GetMetadata<DeviceEndpoint>() is { } deviceEndpoint)
        {
            return RefusalOfDevice(DeviceCaller.From(context.User), deviceEndpoint);
        }

        var required = endpoint.Metadata.GetOrderedMetadata<PermissionRequirement>();
        if (required.Count == 0 && endpoint.Metadata.GetMetadata<AnyTenantMember>() is null)
        {
            LogUndeclared(logger, endpoint.DisplayName);
            return Forbidden(UndeclaredCode, "This operation declares no permission and is refused.");
        }

        var catalog = context.RequestServices.GetService<AuthorizationCatalog>() ?? AuthorizationCatalog.Empty;
        var subject = context.User.FindFirst("sub")?.Value;
        var signedInAt = SignedInAt(context);
        var access = await AccessAsync(context, catalog, subject).ConfigureAwait(false);
        context.RequestServices.GetRequiredService<ICallerAccess>().Set(access, subject, signedInAt);
        return required.Select(requirement => RefusalOf(requirement, catalog, access, endpoint)).FirstOrDefault(refused => refused is not null)
            ?? RefusalOfOldSignIn(context, endpoint, signedInAt);
    }

    private static ProblemHttpResult? RefusalOfDevice(DeviceCaller? caller, DeviceEndpoint endpoint)
    {
        if (caller is not { } device)
        {
            return Forbidden(ForbiddenCode, "Only an enrolled tablet can do this.");
        }

        return device.Revoked && !endpoint.AllowRevoked
            ? TypedResults.Problem(
                title: "This tablet has been revoked.", statusCode: StatusCodes.Status401Unauthorized,
                type: ProblemTypes.For(RevokedDeviceCode).ToString(),
                extensions: new Dictionary<string, object?> { ["code"] = RevokedDeviceCode })
            : null;
    }

    /// <summary>What the caller may do in the company of the request; nothing when any part of it is unknown.</summary>
    private static async Task<CallerAccess> AccessAsync(HttpContext context, AuthorizationCatalog catalog, string? subject)
    {
        var services = context.RequestServices;

        // A Karry operator in a support session holds no role in the company: the built-in support access applies.
        if (services.GetService<SupportCallContext>()?.Current is not null)
        {
            return CallerAccess.Support(catalog);
        }

        if (services.GetService<ITenantContext>()?.Current is not { } tenant || string.IsNullOrEmpty(subject))
        {
            return CallerAccess.Nobody;
        }

        return services.GetService<IAccessResolver>() is { } resolver
            ? CallerAccess.From(catalog, await resolver.AssignmentsAsync(tenant, subject, context.RequestAborted).ConfigureAwait(false))
            : CallerAccess.Nobody;
    }

    private ProblemHttpResult? RefusalOf(PermissionRequirement requirement, AuthorizationCatalog catalog, CallerAccess access, Endpoint endpoint)
    {
        if (catalog.Permission(requirement.Permission) is null)
        {
            LogUnknown(logger, endpoint.DisplayName, requirement.Permission);
            return Forbidden(UndeclaredCode, "This operation requires a permission that no module declares.");
        }

        return access.Has(requirement.Permission) ? null : Forbidden(ForbiddenCode, "You do not have permission to do this.", requirement.Permission);
    }

    /// <summary>The step-up challenge, when the endpoint asks for a recent sign-in and the caller's is not.</summary>
    private static ProblemHttpResult? RefusalOfOldSignIn(HttpContext context, Endpoint endpoint, DateTimeOffset? signedInAt)
    {
        if (endpoint.Metadata.GetMetadata<RecentSignInRequirement>() is not { } recent)
        {
            return null;
        }

        var now = (context.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        return signedInAt is { } at && now - at <= recent.MaxAge ? null : StepUp(context, recent.MaxAge);
    }

    private static DateTimeOffset? SignedInAt(HttpContext context) =>
        long.TryParse(context.User.FindFirst(AuthTimeClaim)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            && seconds is > 0 and < 253402300800 // year 10000: anything beyond is not a time
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;

    private static ProblemHttpResult Forbidden(string code, string title, string? permission = null)
    {
        var problem = Error.Forbidden(code, title).ToProblem();
        if (permission is not null)
        {
            problem.ProblemDetails.Extensions["permission"] = permission;
        }

        return problem;
    }

    /// <summary>401 with the RFC 9470 challenge, so a client knows to re-authenticate (max_age) and retry.</summary>
    private static ProblemHttpResult StepUp(HttpContext context, TimeSpan maxAge)
    {
        context.Response.Headers.WWWAuthenticate = Challenge((long)maxAge.TotalSeconds);
        return TypedResults.Problem(
            title: "Confirm your identity to make this change.",
            statusCode: StatusCodes.Status401Unauthorized,
            type: ProblemTypes.For(StepUpCode).ToString(),
            extensions: new Dictionary<string, object?> { ["code"] = StepUpCode, ["maxAge"] = (long)maxAge.TotalSeconds });
    }

    /// <summary>The RFC 9470 challenge: the client re-authenticates with <c>max_age</c> and retries.</summary>
    public static string Challenge(long maxAgeSeconds) =>
        $"Bearer error=\"insufficient_user_authentication\", error_description=\"A more recent authentication is required\", max_age={maxAgeSeconds.ToString(CultureInfo.InvariantCulture)}";

    [LoggerMessage(EventId = 1100, Level = LogLevel.Error, Message = "Endpoint {Endpoint} declares no permission; refused")]
    private static partial void LogUndeclared(ILogger logger, string? endpoint);

    [LoggerMessage(EventId = 1101, Level = LogLevel.Error, Message = "Endpoint {Endpoint} requires undeclared permission {Permission}; refused")]
    private static partial void LogUnknown(ILogger logger, string? endpoint, string permission);
}
