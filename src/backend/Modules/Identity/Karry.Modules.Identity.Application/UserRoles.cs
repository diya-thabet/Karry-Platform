using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Domain;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Results;
using Microsoft.Extensions.Options;

namespace Karry.Modules.Identity.Application;

public sealed record ChangeUserRoles(IReadOnlyList<RoleAssignment>? Roles);

/// <summary>
/// What a user's roles demand of a second factor, before and now. <c>Retry</c>: nothing changed in Karry (a repeated
/// request), so the sessions end again when a factor is required, in case the first attempt stopped before.
/// </summary>
public sealed record MfaChange(bool WasRequired, bool Required, bool Retry)
{
    /// <summary>The sessions end when a factor becomes required, or again on a retry while it is.</summary>
    public bool EndsSessions => Required && (Newly || Retry);

    private bool Newly => !WasRequired;
}

/// <summary>The user an administrator acts on: 404 outside the caller's sites, 403 when the user also works elsewhere.</summary>
internal static class ManagedUsers
{
    public static async Task<Result<UserAccount>> FindAsync(IIdentityStore store, UserAdministration administration, Guid userId, CancellationToken cancellationToken)
    {
        var user = userId == Guid.Empty ? null : await store.FindUserAsync(new UserId(userId), cancellationToken).ConfigureAwait(false);
        if (user is null || !administration.CanSee(user))
        {
            return UserAdministration.NotFound;
        }

        return administration.CanManage(user) ? user : Error.Forbidden("identity.scope_exceeded", "This user also works outside the sites you manage.");
    }
}

/// <summary>
/// Keeps Keycloak's <c>mfa-required</c> in step with what a user's roles demand (US-P1-IAM-02). When a second factor
/// becomes required, the user's sessions end, so the next sign-in asks for it at once.
/// </summary>
public sealed class MfaSync(IIdentityProvider provider)
{
    /// <param name="user">The user whose roles changed (nothing to do without a Keycloak account).</param>
    /// <param name="change">What the roles demanded before and demand now.</param>
    /// <param name="cancellationToken">Cancels the Keycloak calls.</param>
    public async Task ApplyAsync(UserAccount user, MfaChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(change);
        if (user.Subject is null)
        {
            return; // field users have no Keycloak account
        }

        await provider.SetMfaRequiredAsync(user.Subject, change.Required, cancellationToken).ConfigureAwait(false);
        if (change.EndsSessions)
        {
            await provider.SignOutAsync(user.Subject, cancellationToken).ConfigureAwait(false);
        }
    }
}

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
        if (administration.CheckGrant(roles, command.Roles) is { } refused)
        {
            return refused;
        }

        if (TouchesPrivilege(roles, user, command.Roles) && StepUp.Check(caller, clock) is { } stepUp)
        {
            return stepUp;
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

/// <summary>
/// Sends a new invitation link to an invited user (expired or lost link); the previous link stops working. Same scope
/// rules as the other user changes.
/// </summary>
public sealed class ResendInvitationHandler(
    IIdentityStore store, IInvitationSender sender, ITenantDirectory tenants, ITenantContext tenant, IOptions<IdentityOptions> options,
    TimeProvider clock, UserAdministration administration)
{
    public async Task<Result<InvitedUser>> HandleAsync(Guid userId, CancellationToken cancellationToken)
    {
        var managed = await ManagedUsers.FindAsync(store, administration, userId, cancellationToken).ConfigureAwait(false);
        if (!managed.IsSuccess)
        {
            return managed.Error;
        }

        var user = managed.Value;
        var previous = await store.FindOpenInvitationAsync(user.Id, cancellationToken).ConfigureAwait(false);
        if (previous is null)
        {
            return Error.BusinessRule("identity.not_invited", "This user already accepted their invitation or was deactivated.");
        }

        var reissued = user.Reinvite(clock, previous, administration.Subject);
        if (!reissued.IsSuccess)
        {
            return reissued.Error;
        }

        var (invitation, token) = reissued.Value;
        store.Add(invitation);
        var saved = await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        if (!saved.IsSuccess)
        {
            return saved.Error;
        }

        var company = await tenants.FindAsync(tenant.Current!.Value, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Tenant {tenant.Current} is not in the catalog.");
        var delivered = await sender.SendAsync(InviteUserHandler.MessageFor(options.Value, company, user, invitation, token), cancellationToken)
            .ConfigureAwait(false);
        return new InvitedUser(user.Id.Value, invitation.Id.Value, invitation.ExpiresAt, delivered);
    }
}
