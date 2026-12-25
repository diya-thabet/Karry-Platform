using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Identity.Application;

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
