using Karry.BuildingBlocks.Tenancy;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Identity.Application;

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
        var managed = await ManagedUsers.FindAsync(store, administration, userId, cancellationToken).ConfigureAwait(false);
        if (!managed.IsSuccess)
        {
            return managed.Error;
        }

        var user = managed.Value;
        if (user.Subject is not null && user.Subject == callerSubject)
        {
            return Error.BusinessRule("identity.cannot_deactivate_self", "You cannot deactivate your own account.");
        }

        if (user.Deactivate(clock, callerSubject) && await store.SaveAsync(cancellationToken).ConfigureAwait(false) is { IsSuccess: false } failed)
        {
            return failed.Error!;
        }

        if (user.Subject is not null)
        {
            revocations.Forget(tenant.Current!.Value, user.Subject);
            await provider.DisableAndSignOutAsync(user.Subject, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }
}
