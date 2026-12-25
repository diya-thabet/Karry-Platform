using Karry.SharedKernel.Results;

namespace Karry.Modules.Identity.Application;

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
        var managed = await ManagedUsers.FindAsync(store, administration, userId, cancellationToken).ConfigureAwait(false);
        if (!managed.IsSuccess)
        {
            return managed.Error;
        }

        var set = managed.Value.SetPin(clock, command.Pin, administration.Subject);
        if (!set.IsSuccess)
        {
            return set.Error;
        }

        return await store.SaveAsync(cancellationToken).ConfigureAwait(false);
    }
}
