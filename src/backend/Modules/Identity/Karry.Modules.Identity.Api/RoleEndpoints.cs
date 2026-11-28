using FluentValidation;
using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Identity.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Karry.SharedKernel.Results;

using static Karry.Modules.Identity.Api.IdentityResponses;

namespace Karry.Modules.Identity.Api;

/// <summary>Roles and field levels (US-P1-IAM-05, US-P1-IAM-07): the permission catalogue, the company's roles, custom roles and their changes.</summary>
internal static class RoleEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        MapReads(endpoints);
        MapChanges(endpoints);
    }

    /// <summary>The permission catalogue and the company's roles.</summary>
    private static void MapReads(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/permissions", PermissionCatalog)
            .RequirePermission(IdentityPermissions.RolesRead)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("GetPermissionCatalog");

        endpoints.MapGet("/roles", ListRolesAsync)
            .RequirePermission(IdentityPermissions.RolesRead)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("ListRoles");

        endpoints.MapGet("/roles/{code}", GetRoleAsync)
            .RequirePermission(IdentityPermissions.RolesRead)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetRole");
    }

    /// <summary>Custom roles: create, change, field levels, delete.</summary>
    private static void MapChanges(IEndpointRouteBuilder endpoints)
    {
        // Privileged changes answer 401 auth.step_up_required unless the sign-in is recent (US-P1-IAM-05 AC3).
        endpoints.MapPost("/roles", CreateRoleAsync)
            .RequirePermission(IdentityPermissions.RolesManage)
            .Validate<CreateRole>()
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("CreateRole");

        endpoints.MapPut("/roles/{code}", ChangeRoleAsync)
            .RequirePermission(IdentityPermissions.RolesManage)
            .AddEndpointFilter(AddressedRoleExists)
            .Validate<ChangeRole>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("ChangeRole");

        endpoints.MapPut("/roles/{code}/field-levels", ChangeFieldLevelsAsync)
            .RequirePermission(IdentityPermissions.RolesManage)
            .AddEndpointFilter(AddressedRoleExists)
            .Validate<ChangeFieldLevels>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("ChangeRoleFieldLevels");

        endpoints.MapDelete("/roles/{code}", DeleteRoleAsync)
            .RequirePermission(IdentityPermissions.RolesManage)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("DeleteRole");
    }

    /// <summary>
    /// The addressed role first (before the body is validated): a code this company does not have is "not found"
    /// whatever the request says, so another tenant's role code learns nothing (tenant-isolation suite).
    /// </summary>
    private static async ValueTask<object?> AddressedRoleExists(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var roles = await http.RequestServices.GetRequiredService<RoleDirectory>().LoadAsync(http.RequestAborted).ConfigureAwait(false);
        return http.GetRouteValue("code") is string code && roles.Find(code) is not null
            ? await next(context).ConfigureAwait(false)
            : RoleAdministration.NotFound.ToProblem();
    }

    private static Ok<PermissionCatalogResponse> PermissionCatalog([FromServices] AuthorizationCatalog catalog) =>
        TypedResults.Ok(new PermissionCatalogResponse(
            [.. catalog.Permissions.OrderBy(p => p.Code, StringComparer.Ordinal)
                .Select(p => new PermissionResponse(p.Code, p.Module, p.Scope.ToString().ToLowerInvariant(), p.Privileged))],
            [.. catalog.SensitiveFields.OrderBy(f => f.Code, StringComparer.Ordinal)
                .Select(f => new SensitiveFieldResponse(f.Code, f.Module, f.Fallback.ToString().ToLowerInvariant()))]));

    private static async Task<Ok<RoleList>> ListRolesAsync([FromServices] RoleDirectory roles, CancellationToken cancellationToken) =>
        TypedResults.Ok(new RoleList([.. (await roles.LoadAsync(cancellationToken).ConfigureAwait(false)).All.Select(ToResponse)]));

    private static async Task<Results<Ok<RoleResponse>, ProblemHttpResult>> GetRoleAsync(
        string code, HttpResponse response, [FromServices] RoleDirectory roles, CancellationToken cancellationToken) =>
        (await roles.LoadAsync(cancellationToken).ConfigureAwait(false)).Find(code) is { } role
            ? Tagged(role, response)
            : RoleAdministration.NotFound.ToProblem();

    private static Ok<RoleResponse> Tagged(RoleView role, HttpResponse response)
    {
        response.SetETag(role.Version);
        return TypedResults.Ok(ToResponse(role));
    }

    private static async Task<Results<Created<RoleResponse>, ProblemHttpResult>> CreateRoleAsync(
        CreateRole request, [FromServices] RoleAdministration roles, CancellationToken cancellationToken)
    {
        var result = await roles.CreateAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/identity/roles/{result.Value.Code}", ToResponse(result.Value))
            : result.Error.ToProblem();
    }

    /// <summary><c>If-Match</c> on the role changes: the <c>ETag</c> (or <c>version</c>) the form was filled from (H-C1).</summary>
    private static Task<Results<Ok<RoleResponse>, ProblemHttpResult>> ChangeRoleAsync(
        string code, ChangeRole request, [FromHeader(Name = "If-Match")] string? ifMatch, [AsParameters] RoleCall call) =>
        ChangedAsync(ifMatch, call.Response, version => call.Roles.ChangeAsync(code, request, call.CancellationToken, version));

    private static Task<Results<Ok<RoleResponse>, ProblemHttpResult>> ChangeFieldLevelsAsync(
        string code, ChangeFieldLevels request, [FromHeader(Name = "If-Match")] string? ifMatch, [AsParameters] RoleCall call) =>
        ChangedAsync(ifMatch, call.Response, version => call.Roles.ChangeFieldLevelsAsync(code, request, call.CancellationToken, version));

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteRoleAsync(string code, [FromHeader(Name = "If-Match")] string? ifMatch, [AsParameters] RoleCall call)
    {
        var expected = RecordVersionHttp.Expected(ifMatch);
        if (!expected.IsSuccess)
        {
            return expected.Error.ToProblem();
        }

        var result = await call.Roles.DeleteAsync(code, call.CancellationToken, expected.Value).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.NoContent() : result.Error.ToProblem();
    }

    /// <summary>A role change on the version the form was filled from: the changed role with its new ETag, or the problem.</summary>
    private static async Task<Results<Ok<RoleResponse>, ProblemHttpResult>> ChangedAsync(
        string? ifMatch, HttpResponse response, Func<uint?, Task<Result<RoleView>>> change)
    {
        var expected = RecordVersionHttp.Expected(ifMatch);
        if (!expected.IsSuccess)
        {
            return expected.Error.ToProblem();
        }

        var result = await change(expected.Value).ConfigureAwait(false);
        return result.IsSuccess ? Tagged(result.Value, response) : result.Error.ToProblem();
    }
}

/// <summary>What a role change needs: the role administration, the response (its ETag) and the call's cancellation.</summary>
internal sealed record RoleCall([FromServices] RoleAdministration Roles, HttpResponse Response, CancellationToken CancellationToken);
