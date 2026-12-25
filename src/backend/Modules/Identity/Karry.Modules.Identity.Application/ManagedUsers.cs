using Karry.Modules.Identity.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Identity.Application;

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
