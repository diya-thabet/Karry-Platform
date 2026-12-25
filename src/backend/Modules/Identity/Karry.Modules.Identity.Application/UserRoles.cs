using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Identity.Application;

public sealed record ChangeUserRoles(IReadOnlyList<RoleAssignment>? Roles);

/// <summary>
/// Replaces a user's role assignments (US-P1-IAM-06 AC1, threat T-13). Same scope rules as deactivation (404 outside
/// the caller's sites, 403 when the user also works elsewhere); nobody changes their own roles; the new assignments
/// pass <see cref="UserAdministration.CheckGrant"/>; adding or removing a privileged role or a privileged permission
/// needs a recent sign-in. Karry first, then Keycloak (idempotent: repeating the request repairs a Keycloak failure).
/// </summary>
public sealed class ChangeUserRolesHandler(
    IIdentityStore store, RoleDirectory directory, UserAdministration administration, ICallerAccess caller, IAccessCache cache,
    MfaSync mfa, ITenantContext tenant, TimeProvider clock)
{
    /// <summary>
    /// With <paramref name="expectedVersion"/> (the form's <c>If-Match</c>), only the version of the user the
    /// administrator looked at is changed; otherwise <see cref="RecordVersions.Conflict"/> and nothing is saved (H-C1).
    /// </summary>
    public async Task<Result<UserAccount>> HandleAsync(Guid userId, ChangeUserRoles command, CancellationToken cancellationToken, uint? expectedVersion = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        var managed = await ManagedUsers.FindAsync(store, administration, userId, cancellationToken).ConfigureAwait(false);
        if (!managed.IsSuccess)
        {
            return managed;
        }

        var user = managed.Value;
        if (OwnOrStale(user, expectedVersion) is { } refusal)
        {
            return refusal;
        }

        var roles = await directory.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (GrantRefusal(roles, user, command.Roles) is { } refused)
        {
            return refused;
        }

        var wasRequired = user.RequiresMfa(roles.Lookup);
        var changed = user.ChangeRoles(clock, command.Roles, roles.Lookup, administration.Subject);
        if (!changed.IsSuccess)
        {
            return changed.Error;
        }

        if (changed.Value && await SaveAsync(cancellationToken).ConfigureAwait(false) is { } failed)
        {
            return failed;
        }

        await mfa.ApplyAsync(user, new MfaChange(wasRequired, user.RequiresMfa(roles.Lookup), Retry: !changed.Value), cancellationToken).ConfigureAwait(false);
        return user;
    }

    /// <summary>Why these roles may not be given: beyond the caller's own rights, or a privileged change without a recent sign-in.</summary>
    private Error? GrantRefusal(TenantRoles roles, UserAccount user, IReadOnlyList<RoleAssignment>? requested)
    {
        if (administration.CheckGrant(roles, requested) is { } refused)
        {
            return refused;
        }

        return TouchesPrivilege(roles, user, requested) ? StepUp.Check(caller, clock) : null;
    }

    /// <summary>Nobody changes their own roles; only the version of the user the administrator looked at changes (H-C1).</summary>
    private Error? OwnOrStale(UserAccount user, uint? expectedVersion)
    {
        if (user.Subject is not null && user.Subject == administration.Subject)
        {
            return Error.BusinessRule("identity.cannot_change_own_roles", "You cannot change your own roles; ask another administrator.");
        }

        return RecordVersions.Matches(user.Version, expectedVersion) ? null : RecordVersions.Conflict;
    }

    /// <summary>An assignment added or removed is privileged: a recent sign-in is needed.</summary>
    private bool TouchesPrivilege(TenantRoles roles, UserAccount user, IReadOnlyList<RoleAssignment>? requested)
    {
        var after = requested?.Where(a => a is not null).ToList() ?? [];
        return user.Roles.Except(after).Concat(after.Except(user.Roles)).Any(a => IsPrivileged(roles, a));
    }

    /// <summary>Saves; the company's cached access is forgotten once the change is stored.</summary>
    private async Task<Error?> SaveAsync(CancellationToken cancellationToken)
    {
        var saved = await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        if (!saved.IsSuccess)
        {
            return saved.Error;
        }

        cache.ForgetTenant(tenant.Current!.Value);
        return null;
    }

    /// <summary>A privileged role (second factor) or one containing a privileged permission; an unknown role counts as privileged.</summary>
    private bool IsPrivileged(TenantRoles roles, RoleAssignment assignment) =>
        roles.Find(assignment.Role) is not { } role
        || role.Privileged
        || role.Permissions.Any(p => directory.Catalog.Permission(p)?.Privileged == true);
}
