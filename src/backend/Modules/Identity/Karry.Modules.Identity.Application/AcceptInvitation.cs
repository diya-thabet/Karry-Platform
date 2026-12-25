using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Domain;
using Karry.SharedKernel.Results;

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
        if (await FindAsync(command.Token!, cancellationToken).ConfigureAwait(false) is not { } invited)
        {
            return Unknown;
        }

        if (Refusal(invited) is { } refused)
        {
            return refused;
        }

        var activated = await provider.ActivateAsync(invited.Subject, command.Password, cancellationToken).ConfigureAwait(false);
        return activated.IsSuccess ? await AcceptAsync(invited, cancellationToken).ConfigureAwait(false) : activated.Error;
    }

    /// <summary>A link that still names someone: the invitation, the user, and the Keycloak account it activates.</summary>
    private sealed record Invited(Invitation Invitation, UserAccount User, string Subject);

    /// <summary>What the token names; null for an unknown or replaced link, and for a user without an account.</summary>
    private async Task<Invited?> FindAsync(string token, CancellationToken cancellationToken)
    {
        var invitation = await store.FindInvitationAsync(Invitation.HashToken(token), cancellationToken).ConfigureAwait(false);
        if (invitation is null || invitation.RevokedAt is not null)
        {
            return null;
        }

        var user = await store.FindUserAsync(invitation.UserId, cancellationToken).ConfigureAwait(false);
        return user?.Subject is { } subject ? new Invited(invitation, user, subject) : null;
    }

    /// <summary>Refuses used or expired links before touching Keycloak; Accept re-checks atomically with the save.</summary>
    private Error? Refusal(Invited invited)
    {
        if (invited.Invitation.AcceptedAt is not null || invited.User.Status != UserStatus.Invited)
        {
            return Error.Conflict("identity.invitation_used", "This invitation was already used.");
        }

        return clock.GetUtcNow() >= invited.Invitation.ExpiresAt
            ? Error.BusinessRule("identity.invitation_expired", "This invitation has expired. Ask your administrator for a new one.")
            : null;
    }

    private async Task<Result<Guid>> AcceptAsync(Invited invited, CancellationToken cancellationToken)
    {
        var accepted = invited.User.Accept(invited.Invitation, clock);
        if (!accepted.IsSuccess)
        {
            return accepted.Error;
        }

        var saved = await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        return saved.IsSuccess ? invited.User.Id.Value : saved.Error;
    }
}
