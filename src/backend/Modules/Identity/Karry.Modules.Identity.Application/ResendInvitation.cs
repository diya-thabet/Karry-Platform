using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Results;
using Microsoft.Extensions.Options;

namespace Karry.Modules.Identity.Application;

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

        var invitation = reissued.Value.Invitation;
        store.Add(invitation);
        var saved = await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        if (!saved.IsSuccess)
        {
            return saved.Error;
        }

        var company = await tenants.FindAsync(tenant.Current!.Value, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Tenant {tenant.Current} is not in the catalog.");
        var delivered = await sender.SendAsync(InviteUserHandler.MessageFor(options.Value, company, user, reissued.Value), cancellationToken)
            .ConfigureAwait(false);
        return new InvitedUser(user.Id.Value, invitation.Id.Value, invitation.ExpiresAt, delivered);
    }
}
