using Karry.Modules.Identity.Domain;

namespace Karry.Modules.Identity.Application;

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
