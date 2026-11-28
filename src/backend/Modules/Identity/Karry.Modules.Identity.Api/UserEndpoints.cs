using System.Security.Claims;
using FluentValidation;
using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Application;
using Karry.Modules.Identity.Domain;
using Karry.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using static Karry.Modules.Identity.Api.IdentityResponses;

namespace Karry.Modules.Identity.Api;

/// <summary>Users: invitations, field users, deactivation, roles, PINs and field accounts (US-P1-IAM-03, US-P1-IAM-06); the signed-in person's own profile and access.</summary>
internal static class UserEndpoints
{
    private const int MaxPageSize = 200;

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        MapChanges(endpoints);
        MapAccounts(endpoints);
        MapSelf(endpoints);
    }

    /// <summary>Invitations, field users, deactivation, role changes and a new invitation.</summary>
    private static void MapChanges(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/invitations", InviteAsync)
            .RequirePermission(IdentityPermissions.UsersManage)
            .Validate<InviteUser>()
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("InviteUser");

        // The invitee has no account yet: the token is the credential and names the tenant itself.
        endpoints.MapPost("/invitations/accept", AcceptAsync)
            .AllowAnonymous()
            .AllowWithoutTenant()
            .Validate<AcceptInvitation>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("AcceptInvitation");

        endpoints.MapPost("/field-users", CreateFieldUserAsync)
            .RequirePermission(IdentityPermissions.UsersManage)
            .Validate<CreateFieldUser>()
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("CreateFieldUser");

        endpoints.MapPost("/users/{id:guid}/deactivate", DeactivateAsync)
            .RequirePermission(IdentityPermissions.UsersManage)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("DeactivateUser");

        // Privileged role changes answer 401 auth.step_up_required unless the sign-in is recent (US-P1-IAM-05 AC3).
        endpoints.MapPut("/users/{id:guid}/roles", ChangeRolesAsync)
            .RequirePermission(IdentityPermissions.UsersManage)
            .AddEndpointFilter(AddressedUserVisible)
            .Validate<ChangeUserRoles>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("ChangeUserRoles");

        endpoints.MapPost("/users/{id:guid}/invitation", ResendInvitationAsync)
            .RequirePermission(IdentityPermissions.UsersManage)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("ResendInvitation");
    }

    /// <summary>A field account link, a PIN, and reading users.</summary>
    private static void MapAccounts(IEndpointRouteBuilder endpoints)
    {
        // A field user's PIN, set by an administrator (an imported field user has none yet, P1.14).
        // Who a controller is as a person (ADR-0037 §4): it decides what they may approve, so a recent sign-in (checked by
        // the handler once the user is the caller's to manage).
        endpoints.MapPut("/users/{id:guid}/field-account", LinkFieldAccountAsync)
            .RequirePermission(IdentityPermissions.UsersManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("LinkFieldAccount");

        endpoints.MapPut("/users/{id:guid}/pin", SetPinAsync)
            .RequirePermission(IdentityPermissions.UsersManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("SetUserPin");

        endpoints.MapGet("/users", ListAsync)
            .RequirePermission(IdentityPermissions.UsersRead)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListUsers");

        endpoints.MapGet("/users/{id:guid}", GetAsync)
            .RequirePermission(IdentityPermissions.UsersRead)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetUser");
    }

    /// <summary>The signed-in person: their profile, their field account and their access.</summary>
    private static void MapSelf(IEndpointRouteBuilder endpoints)
    {
        // The signed-in user's own profile (portal header, MFA hint): every member, about themselves only.
        endpoints.MapGet("/me", MeAsync)
            .AccountAccess()
            .AllowAnyTenantMember()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetCurrentUser");

        // Whether the signed-in person's reviews know their field account (R-15): every member, about themselves only.
        endpoints.MapGet("/me/field-account", MyFieldAccountAsync)
            .AccountAccess()
            .AllowAnyTenantMember()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetMyFieldAccount");

        // The signed-in user's own permissions, so the apps show only what they can use: every member, about themselves.
        endpoints.MapGet("/me/access", CurrentAccess)
            .AccountAccess()
            .AllowAnyTenantMember()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetCurrentAccess");
    }

    private static string? Subject(ClaimsPrincipal user) => user.FindFirst("sub")?.Value;

    /// <summary>Users holding a role on one of these sites (a site-scoped caller's list, US-P1-IAM-06 AC2).</summary>
    private static IQueryable<UserAccount> OnSites(IdentityDbContext db, Guid[] sites, Guid? after) => after is { } cursor
        ? db.Users.FromSql($"""
            SELECT *, xmin FROM identity.users WHERE id > {cursor}
              AND EXISTS (SELECT 1 FROM jsonb_array_elements(roles) AS r WHERE (r->>'siteId')::uuid = ANY({sites}))
            """)
        : db.Users.FromSql($"""
            SELECT *, xmin FROM identity.users
            WHERE EXISTS (SELECT 1 FROM jsonb_array_elements(roles) AS r WHERE (r->>'siteId')::uuid = ANY({sites}))
            """);

    /// <summary>The addressed user first (before the body is validated): one outside the caller's sites or company is "not found".</summary>
    private static async ValueTask<object?> AddressedUserVisible(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var user = http.GetRouteValue("id") is string text && Guid.TryParse(text, out var id) && id != Guid.Empty
            ? await http.RequestServices.GetRequiredService<IIdentityStore>().FindUserAsync(new UserId(id), http.RequestAborted).ConfigureAwait(false)
            : null;
        return user is not null && http.RequestServices.GetRequiredService<UserAdministration>().CanSee(user)
            ? await next(context).ConfigureAwait(false)
            : UserAdministration.NotFound.ToProblem();
    }

    /// <summary><c>If-Match</c>: the <c>ETag</c> (or <c>version</c>) of the user the form was filled from; a newer one is a 409 (H-C1).</summary>
    private static async Task<Results<Ok<UserResponse>, ProblemHttpResult>> ChangeRolesAsync(
        Guid id, ChangeUserRoles request, [FromHeader(Name = "If-Match")] string? ifMatch, [AsParameters] RoleChange call)
    {
        var (handler, roles, response, cancellationToken) = call;
        var expected = RecordVersionHttp.Expected(ifMatch);
        if (!expected.IsSuccess)
        {
            return expected.Error.ToProblem();
        }

        var result = await handler.HandleAsync(id, request, cancellationToken, expected.Value).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        response.SetETag(result.Value.Version);
        return TypedResults.Ok(ToResponse(result.Value, await roles.LoadAsync(cancellationToken).ConfigureAwait(false)));
    }

    private static async Task<Results<Ok<InvitedUser>, ProblemHttpResult>> ResendInvitationAsync(
        Guid id, [FromServices] ResendInvitationHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(id, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.Error.ToProblem();
    }

    private static async Task<Results<Created<InvitedUser>, ProblemHttpResult>> InviteAsync(
        InviteUser request, [FromServices] InviteUserHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/identity/users/{result.Value.UserId}", result.Value)
            : result.Error.ToProblem();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> AcceptAsync(
        AcceptInvitation request, [FromServices] AcceptInvitationHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.NoContent() : result.Error.ToProblem();
    }

    private static async Task<Results<Created<UserResponse>, ProblemHttpResult>> CreateFieldUserAsync(
        CreateFieldUser request, [FromServices] CreateFieldUserHandler handler, [FromServices] IdentityDbContext db, [AsParameters] UserReads reads)
    {
        var (_, _, roles, cancellationToken) = reads;
        var result = await handler.HandleAsync(request, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == new UserId(result.Value), cancellationToken).ConfigureAwait(false);
        var tenantRoles = await roles.LoadAsync(cancellationToken).ConfigureAwait(false);
        return TypedResults.Created($"/api/v1/identity/users/{result.Value}", ToResponse(user, tenantRoles));
    }

    /// <summary>Links an office account to the same person's field account (<c>fieldUserId</c>), or unlinks it (<c>null</c>).</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> LinkFieldAccountAsync(
        Guid id, LinkFieldAccount request, [FromServices] LinkFieldAccountHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(id, request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.NoContent() : result.Error.ToProblem();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> SetPinAsync(
        Guid id, SetPin request, [FromServices] SetPinHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(id, request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.NoContent() : result.Error.ToProblem();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DeactivateAsync(
        Guid id, [FromServices] DeactivateUserHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(id, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.NoContent() : result.Error.ToProblem();
    }

    private static async Task<Ok<UserPage>> ListAsync(
        [FromQuery] Guid? cursor, [FromQuery] int? limit, [FromServices] IdentityDbContext db, [AsParameters] UserReads reads)
    {
        var (administration, _, roles, cancellationToken) = reads;
        var size = Math.Clamp(limit ?? 50, 1, MaxPageSize);
        var scope = administration.Access.ScopeOf(IdentityPermissions.UsersRead);
        // Keyset pagination on the UUIDv7 key (creation order). The cursor and site conditions are SQL (EF cannot
        // compare a value-converted ID or look into the roles document; xmin, the concurrency token, is a system column
        // that * does not return); the query filter and row-level security still apply on top of it.
        var users = scope.TenantWide
            ? cursor is { } after ? db.Users.FromSql($"SELECT *, xmin FROM identity.users WHERE id > {after}") : db.Users
            : OnSites(db, [.. scope.Sites], cursor);
        var page = await users.AsNoTracking().OrderBy(u => u.Id).Take(size + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var tenantRoles = await roles.LoadAsync(cancellationToken).ConfigureAwait(false);
        var items = page.Take(size).Select(u => ToResponse(u, tenantRoles)).ToList();
        return TypedResults.Ok(new UserPage(items, page.Count > size ? items[^1].Id : null));
    }

    private static async Task<Results<Ok<UserResponse>, ProblemHttpResult>> GetAsync(
        Guid id, HttpResponse response, [AsParameters] UserReads reads)
    {
        var (administration, store, roles, cancellationToken) = reads;
        // Out of the caller's scope answers like a missing user (US-P1-IAM-06 AC2).
        var user = id == Guid.Empty ? null : await store.FindUserAsync(new UserId(id), cancellationToken).ConfigureAwait(false);
        if (user is null || !administration.CanSee(user))
        {
            return UserAdministration.NotFound.ToProblem();
        }

        response.SetETag(user.Version);
        return TypedResults.Ok(ToResponse(user, await roles.LoadAsync(cancellationToken).ConfigureAwait(false)));
    }

    private static async Task<Results<Ok<UserResponse>, ProblemHttpResult>> MeAsync(
        ClaimsPrincipal caller, [FromServices] IIdentityStore store, [FromServices] RoleDirectory roles, CancellationToken cancellationToken)
    {
        var user = Subject(caller) is { } subject ? await store.FindBySubjectAsync(subject, cancellationToken).ConfigureAwait(false) : null;
        return user is null
            ? SharedKernel.Results.Error.NotFound("identity.user_not_found", "This account has no Karry user in this company.").ToProblem()
            : TypedResults.Ok(ToResponse(user, await roles.LoadAsync(cancellationToken).ConfigureAwait(false)));
    }

    /// <summary>
    /// Whether the signed-in office account is linked to a field account, and whether an unlinked field account has the
    /// person's name (residual R-15, ADR-0037 §9): the console warns that reviews cannot see their own driving.
    /// </summary>
    private static async Task<Results<Ok<MyFieldAccountResponse>, ProblemHttpResult>> MyFieldAccountAsync(
        ClaimsPrincipal caller, [FromServices] IIdentityStore store, CancellationToken cancellationToken)
    {
        var user = Subject(caller) is { } subject ? await store.FindBySubjectAsync(subject, cancellationToken).ConfigureAwait(false) : null;
        if (user is null)
        {
            return SharedKernel.Results.Error.NotFound("identity.user_not_found", "This account has no Karry user in this company.").ToProblem();
        }

        var linked = user.LinkedFieldUserId is not null;
        var namesake = !linked && user.Kind == UserKind.Office
            && await store.UnlinkedFieldNamesakeAsync(user.FirstName, user.LastName, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new MyFieldAccountResponse(linked, namesake));
    }

    private static Ok<AccessResponse> CurrentAccess([FromServices] ICallerAccess caller) =>
        TypedResults.Ok(new AccessResponse([.. caller.Current.Granted.Order(StringComparer.Ordinal)]));
}

/// <summary>What reading users needs: who may see whom, the users, the company's roles (for MFA and names), and the call's cancellation.</summary>
internal sealed record UserReads(
    [FromServices] UserAdministration Administration, [FromServices] IIdentityStore Store, [FromServices] RoleDirectory Roles, CancellationToken CancellationToken);

/// <summary>What changing a user's roles needs: the handler, the company's roles, the response (its ETag) and the call's cancellation.</summary>
internal sealed record RoleChange(
    [FromServices] ChangeUserRolesHandler Handler, [FromServices] RoleDirectory Roles, HttpResponse Response, CancellationToken CancellationToken);
