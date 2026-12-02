using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Identity.Domain;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Identity.Application;

public sealed record AcceptInvitation(string? Token, string? Password);

/// <summary>
/// Accepts an invitation (anonymous: the token is the credential). The tenant comes from the token itself, so the
/// lookup runs under that tenant's row-level security; an unknown, foreign or malformed token gets the same answer.
/// The password goes straight to Keycloak (its policy decides) and is never stored or logged by Karry.
/// </summary>
public sealed class AcceptInvitationHandler(IIdentityStore store, IIdentityProvider provider, ITenantContext tenant, TimeProvider clock)
{
    private static readonly Error Unknown = Error.NotFound("identity.invitation_invalid", "This invitation link is not valid.");

    public async Task<Result<Guid>> HandleAsync(AcceptInvitation command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (Invitation.TenantOf(command.Token) is not { } owner || string.IsNullOrEmpty(command.Password))
        {
            return Unknown;
        }

        tenant.Set(owner);
        var invitation = await store.FindInvitationAsync(Invitation.HashToken(command.Token!), cancellationToken).ConfigureAwait(false);
        var user = invitation is null ? null : await store.FindUserAsync(invitation.UserId, cancellationToken).ConfigureAwait(false);
        if (invitation is null || invitation.RevokedAt is not null || user?.Subject is null)
        {
            return Unknown;
        }

        // Refuse used or expired links before touching Keycloak; Accept re-checks atomically with the save.
        if (invitation.AcceptedAt is not null || user.Status != UserStatus.Invited)
        {
            return Error.Conflict("identity.invitation_used", "This invitation was already used.");
        }

        if (clock.GetUtcNow() >= invitation.ExpiresAt)
        {
            return Error.BusinessRule("identity.invitation_expired", "This invitation has expired. Ask your administrator for a new one.");
        }

        var activated = await provider.ActivateAsync(user.Subject, command.Password, cancellationToken).ConfigureAwait(false);
        if (!activated.IsSuccess)
        {
            return activated.Error;
        }

        var accepted = user.Accept(invitation, clock);
        if (!accepted.IsSuccess)
        {
            return accepted.Error;
        }

        var saved = await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        return saved.IsSuccess ? user.Id.Value : saved.Error;
    }
}

public sealed record CreateFieldUser(string? FirstName, string? LastName, string? EmployeeId, string? Pin, IReadOnlyList<RoleAssignment>? Roles);

/// <summary>A field user with employee ID and PIN (US-P1-IAM-03 AC2); enrolled on a tablet by QR in P1.15.</summary>
public sealed class CreateFieldUserHandler(
    IIdentityStore store, ITenantContext tenant, TimeProvider clock, UserAdministration administration, RoleDirectory directory)
{
    public async Task<Result<Guid>> HandleAsync(CreateFieldUser command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var roles = await directory.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (administration.CheckGrant(roles, command.Roles) is { } refused)
        {
            return refused;
        }

        var current = tenant.Current ?? throw new InvalidOperationException("Creating a user needs a tenant.");
        var user = UserAccount.CreateFieldUser(clock, current, new NewFieldUser(command.FirstName, command.LastName, command.EmployeeId, command.Pin, command.Roles, administration.Subject), roles.Lookup);
        if (!user.IsSuccess)
        {
            return user.Error;
        }

        var added = await store.AddAsync(user.Value, null, cancellationToken).ConfigureAwait(false);
        return added.IsSuccess ? user.Value.Id.Value : added.Error;
    }
}

/// <summary>
/// Deactivates a leaver (US-P1-IAM-03 AC3, TC-P1-IAM-007): Karry first (the API refuses the user's tokens within the
/// revocation cache time), then Keycloak (account disabled, sessions ended). Idempotent: repeating it re-applies the
/// Keycloak part, so a failure there is fixed by retrying. An administrator cannot deactivate themselves. A user
/// outside the caller's scope is "not found" (US-P1-IAM-06 AC2): its existence is not revealed.
/// </summary>
public sealed class DeactivateUserHandler(
    IIdentityStore store, IIdentityProvider provider, IRevocationCache revocations, ITenantContext tenant, TimeProvider clock, UserAdministration administration)
{
    public async Task<Result<bool>> HandleAsync(Guid userId, CancellationToken cancellationToken)
    {
        var callerSubject = administration.Subject;
        var user = userId == Guid.Empty ? null : await store.FindUserAsync(new UserId(userId), cancellationToken).ConfigureAwait(false);
        if (user is null || !administration.CanSee(user))
        {
            return UserAdministration.NotFound;
        }

        if (!administration.CanManage(user))
        {
            return Error.Forbidden("identity.scope_exceeded", "This user also works outside the sites you manage.");
        }

        if (user.Subject is not null && user.Subject == callerSubject)
        {
            return Error.BusinessRule("identity.cannot_deactivate_self", "You cannot deactivate your own account.");
        }

        if (user.Deactivate(clock, callerSubject))
        {
            var saved = await store.SaveAsync(cancellationToken).ConfigureAwait(false);
            if (!saved.IsSuccess)
            {
                return saved.Error;
            }
        }

        if (user.Subject is not null)
        {
            revocations.Forget(tenant.Current!.Value, user.Subject);
            await provider.DisableAndSignOutAsync(user.Subject, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }
}

public sealed record SetPin(string? Pin);

/// <summary>
/// Sets a field user's PIN (an imported field user has none until then; also a forgotten PIN). The caller manages the
/// user (same scope rules as deactivation); the PIN is hashed at once and never stored, logged or ledgered in clear.
/// </summary>
public sealed class SetPinHandler(IIdentityStore store, TimeProvider clock, UserAdministration administration)
{
    public async Task<Result<bool>> HandleAsync(Guid userId, SetPin command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var user = userId == Guid.Empty ? null : await store.FindUserAsync(new UserId(userId), cancellationToken).ConfigureAwait(false);
        if (user is null || !administration.CanSee(user))
        {
            return UserAdministration.NotFound;
        }

        if (!administration.CanManage(user))
        {
            return Error.Forbidden("identity.scope_exceeded", "This user also works outside the sites you manage.");
        }

        var set = user.SetPin(clock, command.Pin, administration.Subject);
        if (!set.IsSuccess)
        {
            return set.Error;
        }

        return await store.SaveAsync(cancellationToken).ConfigureAwait(false);
    }
}

public sealed record LinkFieldAccount(Guid? FieldUserId);

/// <summary>
/// Links an office account to the same person's field account, or unlinks it (ADR-0037 §4): separation of duties then
/// sees the controller who also drives as one person. The caller manages the user; a field account links to one office
/// account at most; the change is ledgered under the caller's name.
/// </summary>
public sealed class LinkFieldAccountHandler(IIdentityStore store, TimeProvider clock, UserAdministration administration, ICallerAccess caller)
{
    public static readonly Error FieldUserNotFound = Error.Validation("identity.field_user_not_found", "No such field account in this company.");

    public static readonly Error AlreadyLinked = Error.Conflict("identity.field_account_linked", "This field account is already linked to another office account.");

    public async Task<Result<bool>> HandleAsync(Guid userId, LinkFieldAccount command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var user = userId == Guid.Empty ? null : await store.FindUserAsync(new UserId(userId), cancellationToken).ConfigureAwait(false);
        if (user is null || !administration.CanSee(user))
        {
            return UserAdministration.NotFound;
        }

        if (!administration.CanManage(user))
        {
            return Error.Forbidden("identity.scope_exceeded", "This user also works outside the sites you manage.");
        }

        // The link decides what a controller may approve (ADR-0037 §4): a recent sign-in, checked once the user is known to
        // be the caller's to manage (another company's user stays a 404, as for roles).
        if (StepUp.Check(caller, clock) is { } stepUp)
        {
            return stepUp;
        }

        UserAccount? field = null;
        if (command.FieldUserId is { } fieldId)
        {
            field = fieldId == Guid.Empty ? null : await store.FindUserAsync(new UserId(fieldId), cancellationToken).ConfigureAwait(false);
            if (field is null)
            {
                return FieldUserNotFound;
            }

            if (await store.FieldAccountLinkedAsync(fieldId, user.Id, cancellationToken).ConfigureAwait(false))
            {
                return AlreadyLinked;
            }
        }

        var linked = user.LinkFieldAccount(clock, field, administration.Subject);
        if (!linked.IsSuccess)
        {
            return linked.Error;
        }

        return linked.Value ? await store.SaveAsync(cancellationToken).ConfigureAwait(false) : false;
    }
}

/// <summary>First Tenant Admin of a new tenant (US-P1-TEN-01 AC1), called by the Tenancy module after provisioning.</summary>
public sealed class FirstAdminInvitation(IIdentityStore store, InviteUserHandler invite, ITenantContext context) : IFirstAdminInvitation
{
    public async Task<Result<FirstAdminInvitationResult>> InviteAsync(
        TenantId tenant, string firstName, string lastName, string email, string? actor, CancellationToken cancellationToken)
    {
        context.Set(tenant);
        if (await store.HasAdministratorAsync(cancellationToken).ConfigureAwait(false))
        {
            return new FirstAdminInvitationResult(Invited: false, Delivered: false);
        }

        var invited = await invite.InviteAsync(new InviteUser(firstName, lastName, email, null, [new RoleAssignment(Roles.TenantAdmin, null)]), actor, null, cancellationToken)
            .ConfigureAwait(false);
        return invited.IsSuccess ? new FirstAdminInvitationResult(Invited: true, invited.Value.Delivered) : invited.Error;
    }
}
