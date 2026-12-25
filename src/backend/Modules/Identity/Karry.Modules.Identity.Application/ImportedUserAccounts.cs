using System.Diagnostics.CodeAnalysis;
using Karry.BuildingBlocks.Outbox;
using Karry.Modules.Identity.Domain;
using Karry.Modules.Tenancy.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Karry.Modules.Identity.Application;

/// <summary>
/// Second step of a users import (ADR-0027 §5): for an invited user saved without a Keycloak account (only the import
/// does that; the API links the account before saving), creates the account, issues a fresh invitation (the first
/// token was never sent) and delivers it. Runs from the Identity outbox, retried until done; an account that already
/// belongs to someone else in Keycloak cannot be fixed by retrying, so it is logged and left (the user stays invited).
/// </summary>
public sealed partial class ImportedUserAccounts(
    IIdentityStore store, IIdentityProvider provider, IInvitationSender sender, RoleDirectory directory, ITenantDirectory tenants,
    IOptions<IdentityOptions> options, TimeProvider clock, ILogger<ImportedUserAccounts> logger) : IDomainEventSubscriber<UserInvited>
{
    public async Task HandleAsync(UserInvited domainEvent, DomainEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        ArgumentNullException.ThrowIfNull(context);
        var user = await store.FindUserAsync(new UserId(domainEvent.UserId), cancellationToken).ConfigureAwait(false);
        if (!AwaitsAccount(user))
        {
            return;
        }

        if (await CreateAccountAsync(user, cancellationToken).ConfigureAwait(false) is not { } subject)
        {
            return;
        }

        user.LinkAccount(subject);
        var previous = await store.FindOpenInvitationAsync(user.Id, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Imported user {user.Id} has no open invitation.");
        var reissued = user.Reinvite(clock, previous, domainEvent.Actor).Value;
        store.Add(reissued.Invitation);
        var saved = await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        if (!saved.IsSuccess)
        {
            throw new InvalidOperationException($"Imported user {user.Id} changed meanwhile: {saved.Error!.Code}.");
        }

        var company = await tenants.FindAsync(user.TenantId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Tenant {user.TenantId} is not in the catalog.");
        await sender.SendAsync(InviteUserHandler.MessageFor(options.Value, company, user, reissued), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>An invited user the import saved without a Keycloak account.</summary>
    private static bool AwaitsAccount([NotNullWhen(true)] UserAccount? user)
    {
        if (user is null || user.Subject is not null)
        {
            return false;
        }

        return user.Status == UserStatus.Invited;
    }

    /// <summary>
    /// The new Keycloak account's subject; null when the username already belongs to another account (logged: retrying
    /// cannot fix it). Any other failure throws, so the outbox retries.
    /// </summary>
    private async Task<string?> CreateAccountAsync(UserAccount user, CancellationToken cancellationToken)
    {
        var roles = await directory.LoadAsync(cancellationToken).ConfigureAwait(false);
        var username = user.Email ?? user.Phone!.TrimStart('+');
        var account = await provider.CreateAccountAsync(
            new NewAccount(user.TenantId, username, user.Email, user.FirstName, user.LastName, user.RequiresMfa(roles.Lookup)), cancellationToken).ConfigureAwait(false);
        if (account.IsSuccess)
        {
            return account.Value;
        }

        if (account.Error!.Code != "identity.account_exists")
        {
            throw new InvalidOperationException($"Keycloak account of imported user {user.Id} not created: {account.Error.Code}.");
        }

        LogAccountTaken(logger, user.Id.Value);
        return null;
    }

    [LoggerMessage(EventId = 2110, Level = LogLevel.Warning,
        Message = "Imported user {UserId}: the Keycloak username belongs to another account; the user stays invited without an account.")]
    private static partial void LogAccountTaken(ILogger logger, Guid userId);
}
