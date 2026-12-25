using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Identity.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Identity.Application;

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
        var managed = await ManagedUsers.FindAsync(store, administration, userId, cancellationToken).ConfigureAwait(false);
        if (!managed.IsSuccess)
        {
            return managed.Error;
        }

        // The link decides what a controller may approve (ADR-0037 §4): a recent sign-in, checked once the user is known to
        // be the caller's to manage (another company's user stays a 404, as for roles).
        if (StepUp.Check(caller, clock) is { } stepUp)
        {
            return stepUp;
        }

        var field = await FieldAccountAsync(command.FieldUserId, managed.Value.Id, cancellationToken).ConfigureAwait(false);
        if (!field.IsSuccess)
        {
            return field.Error;
        }

        var linked = managed.Value.LinkFieldAccount(clock, field.Value, administration.Subject);
        if (!linked.IsSuccess)
        {
            return linked.Error;
        }

        return linked.Value ? await store.SaveAsync(cancellationToken).ConfigureAwait(false) : false;
    }

    /// <summary>The field account to link; none to unlink. An unknown one, or one linked to another office account, is refused.</summary>
    private async Task<Result<UserAccount?>> FieldAccountAsync(Guid? fieldUserId, UserId office, CancellationToken cancellationToken)
    {
        if (fieldUserId is not { } fieldId)
        {
            return Result.Success<UserAccount?>(null);
        }

        var field = fieldId == Guid.Empty ? null : await store.FindUserAsync(new UserId(fieldId), cancellationToken).ConfigureAwait(false);
        if (field is null)
        {
            return FieldUserNotFound;
        }

        return await store.FieldAccountLinkedAsync(fieldId, office, cancellationToken).ConfigureAwait(false) ? AlreadyLinked : field;
    }
}
