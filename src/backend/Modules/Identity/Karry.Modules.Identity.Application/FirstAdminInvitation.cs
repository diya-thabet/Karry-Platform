using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Identity.Domain;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Identity.Application;

/// <summary>First Tenant Admin of a new tenant (US-P1-TEN-01 AC1), called by the Tenancy module after provisioning.</summary>
public sealed class FirstAdminInvitation(IIdentityStore store, InviteUserHandler invite, ITenantContext context) : IFirstAdminInvitation
{
    public async Task<Result<FirstAdminInvitationResult>> InviteAsync(TenantId tenant, FirstAdminToInvite admin, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(admin);
        context.Set(tenant);
        if (await store.HasAdministratorAsync(cancellationToken).ConfigureAwait(false))
        {
            return new FirstAdminInvitationResult(Invited: false, Delivered: false);
        }

        var invited = await invite.InviteAsync(
            new InviteUser(admin.FirstName, admin.LastName, admin.Email, null, [new RoleAssignment(Roles.TenantAdmin, null)]), admin.InvitedBy, null, cancellationToken)
            .ConfigureAwait(false);
        return invited.IsSuccess ? new FirstAdminInvitationResult(Invited: true, invited.Value.Delivered) : invited.Error;
    }
}
