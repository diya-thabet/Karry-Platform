using Karry.BuildingBlocks.Api;
using Karry.Modules.Identity.Application;
using Karry.Modules.Identity.Domain;

namespace Karry.Modules.Identity.Api;

public sealed record RoleAssignmentDto(string Role, Guid? SiteId);

/// <summary>
/// A user; <c>pinSet</c> tells whether a field user has a PIN (an imported one has none until an administrator sets it);
/// <c>linkedFieldUserId</c> is an office account's link to the same person's field account (ADR-0037 §4).
/// </summary>
public sealed record UserResponse(
    Guid Id, string Kind, string Status, string FirstName, string LastName, string? Email, string? Phone, string? EmployeeId,
    IReadOnlyList<RoleAssignmentDto> Roles, bool RequiresMfa, DateTimeOffset CreatedAt, DateTimeOffset? DeactivatedAt, bool PinSet, string Version,
    Guid? LinkedFieldUserId);

public sealed record UserPage(IReadOnlyList<UserResponse> Items, Guid? NextCursor);

/// <summary>A role: default (name translated by the apps from the code) or custom; field levels of every declared field.</summary>
public sealed record RoleResponse(
    string Code, bool IsDefault, string? Name, string? Description, string? BasedOn, bool Office, bool Privileged,
    IReadOnlyList<string> Permissions, IReadOnlyDictionary<string, string> FieldLevels, string Version);

public sealed record RoleList(IReadOnlyList<RoleResponse> Items);

public sealed record PermissionResponse(string Code, string Module, string Scope, bool Privileged);

public sealed record SensitiveFieldResponse(string Code, string Module, string Fallback);

/// <summary>What roles can contain: every permission and sensitive field the modules declare.</summary>
public sealed record PermissionCatalogResponse(IReadOnlyList<PermissionResponse> Permissions, IReadOnlyList<SensitiveFieldResponse> SensitiveFields);

/// <summary>The permissions the caller holds at some scope (display only: every call is still checked).</summary>
public sealed record AccessResponse(IReadOnlyList<string> Permissions);

/// <summary>
/// The signed-in person and their field account (ADR-0037 §4): <c>linked</c> when their reviews know it;
/// <c>unlinkedNamesake</c> when a field account with their name exists that no office account links (residual R-15).
/// </summary>
public sealed record MyFieldAccountResponse(bool Linked, bool UnlinkedNamesake);

/// <summary>The API's answers built from the domain: users with their roles, and roles with their permissions and field levels.</summary>
internal static class IdentityResponses
{
    public static UserResponse ToResponse(UserAccount u, TenantRoles roles) =>
        new(u.Id.Value, u.Kind.ToString().ToLowerInvariant(), u.Status.ToString().ToLowerInvariant(), u.FirstName, u.LastName, u.Email, u.Phone, u.EmployeeId,
            [.. u.Roles.Select(r => new RoleAssignmentDto(r.Role, r.SiteId))], u.RequiresMfa(roles.Lookup), u.CreatedAt, u.DeactivatedAt,
            u.PinHash is not null, RecordVersionHttp.ETag(u.Version), u.LinkedFieldUserId);

    public static RoleResponse ToResponse(RoleView role) =>
        new(role.Code, role.IsDefault, role.Name, role.Description, role.BasedOn, role.Office, role.Privileged,
            [.. role.Permissions.Order(StringComparer.Ordinal)],
            role.FieldLevels.OrderBy(f => f.Key, StringComparer.Ordinal).ToDictionary(f => f.Key, f => f.Value.ToString().ToLowerInvariant(), StringComparer.Ordinal),
            RecordVersionHttp.ETag(role.Version));
}
