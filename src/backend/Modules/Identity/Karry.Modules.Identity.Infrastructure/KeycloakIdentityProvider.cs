using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Karry.Modules.Identity.Application;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.Options;

namespace Karry.Modules.Identity.Infrastructure;

/// <summary><see cref="IIdentityProvider"/> over the Keycloak admin REST API: the accounts of office users, and each tenant's organization.</summary>
internal sealed class KeycloakIdentityProvider(KeycloakAdminApi api, KeycloakAppAddresses addresses, IOptions<IdentityOptions> identity) : IIdentityProvider
{
    public async Task<Result<string>> CreateAccountAsync(NewAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        using var created = await api.SendAsync(HttpMethod.Post, "users", new
        {
            username = account.Username,
            email = account.Email,
            emailVerified = account.Email is not null,
            firstName = account.FirstName,
            lastName = account.LastName,
            enabled = false,
            attributes = new Dictionary<string, string[]> { [KeycloakAttributes.Tenant] = [account.Tenant.ToString()] },
        }, cancellationToken).ConfigureAwait(false);

        string subject;
        if (created.StatusCode == HttpStatusCode.Created)
        {
            subject = created.Headers.Location!.Segments[^1];
        }
        else if (created.StatusCode == HttpStatusCode.Conflict
            && await FindAdoptableAsync(account, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            subject = existing;
        }
        else if (created.StatusCode == HttpStatusCode.Conflict)
        {
            return Error.Conflict("identity.account_exists", "This e-mail or phone number already has a Karry account (possibly in another company).");
        }
        else
        {
            throw await KeycloakAdminApi.FailureAsync(created, "create user", cancellationToken).ConfigureAwait(false);
        }

        if (account.MfaRequired)
        {
            await SetMfaRequiredAsync(subject, required: true, cancellationToken).ConfigureAwait(false);
        }

        return subject;
    }

    public async Task SetMfaRequiredAsync(string subject, bool required, CancellationToken cancellationToken)
    {
        using var role = await api.SendAsync(HttpMethod.Get, $"roles/{api.Options.MfaRole}", null, cancellationToken).ConfigureAwait(false);
        var representation = await KeycloakAdminApi.Ensure(role, "read role").Content.ReadFromJsonAsync<JsonObject>(cancellationToken).ConfigureAwait(false);
        // POST adds, DELETE removes the mapping; both succeed when it is already as asked (idempotent). An account
        // removed from Keycloak has nothing to sync (like deactivation).
        using var mapped = await api.SendAsync(required ? HttpMethod.Post : HttpMethod.Delete, $"users/{subject}/role-mappings/realm",
            new[] { representation }, cancellationToken).ConfigureAwait(false);
        if (mapped.StatusCode != HttpStatusCode.NotFound)
        {
            KeycloakAdminApi.Ensure(mapped, required ? "map role" : "unmap role");
        }
    }

    public async Task SignOutAsync(string subject, CancellationToken cancellationToken)
    {
        using var logout = await api.SendAsync(HttpMethod.Post, $"users/{subject}/logout", null, cancellationToken).ConfigureAwait(false);
        if (logout.StatusCode != HttpStatusCode.NotFound)
        {
            KeycloakAdminApi.Ensure(logout, "end sessions");
        }
    }

    public async Task<Result<string>> ActivateAsync(string subject, string password, CancellationToken cancellationToken)
    {
        using var reset = await api.SendAsync(HttpMethod.Put, $"users/{subject}/reset-password",
            new { type = "password", value = password, temporary = false }, cancellationToken).ConfigureAwait(false);
        if (reset.StatusCode == HttpStatusCode.BadRequest)
        {
            var problem = await reset.Content.ReadFromJsonAsync<JsonObject>(cancellationToken).ConfigureAwait(false);
            return Error.Validation("identity.password_rejected",
                problem?["error_description"]?.GetValue<string>() ?? "The password does not meet the password policy.");
        }

        KeycloakAdminApi.Ensure(reset, "set password");
        using var enabled = await api.SendAsync(HttpMethod.Put, $"users/{subject}", new { enabled = true }, cancellationToken).ConfigureAwait(false);
        KeycloakAdminApi.Ensure(enabled, "enable user");
        return subject;
    }

    public async Task DisableAndSignOutAsync(string subject, CancellationToken cancellationToken)
    {
        using var disabled = await api.SendAsync(HttpMethod.Put, $"users/{subject}", new { enabled = false }, cancellationToken).ConfigureAwait(false);
        if (disabled.StatusCode != HttpStatusCode.NotFound)
        {
            KeycloakAdminApi.Ensure(disabled, "disable user");
            using var logout = await api.SendAsync(HttpMethod.Post, $"users/{subject}/logout", null, cancellationToken).ConfigureAwait(false);
            KeycloakAdminApi.Ensure(logout, "end sessions");
        }
    }

    public async Task EnsureTenantAsync(TenantId tenant, string slug, string name, CancellationToken cancellationToken)
    {
        using var found = await api.SendAsync(HttpMethod.Get, $"organizations?q={KeycloakAttributes.Tenant}:{tenant}&briefRepresentation=true", null, cancellationToken).ConfigureAwait(false);
        var organizations = await KeycloakAdminApi.Ensure(found, "find organization").Content.ReadFromJsonAsync<JsonArray>(cancellationToken).ConfigureAwait(false);
        if (organizations is not { Count: > 0 })
        {
            // Organization names are unique in a realm, company names are not: the slug makes it unique.
            using var created = await api.SendAsync(HttpMethod.Post, "organizations", new
            {
                name = $"{name} ({slug})",
                alias = slug,
                enabled = true,
                attributes = new Dictionary<string, string[]> { [KeycloakAttributes.Tenant] = [tenant.ToString()] },
            }, cancellationToken).ConfigureAwait(false);
            if (created.StatusCode != HttpStatusCode.Conflict)
            {
                KeycloakAdminApi.Ensure(created, "create organization");
            }
        }

        await addresses.AllowAsync(identity.Value.PortalFor(slug), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A disabled account of the same tenant with this username, left by an invitation that failed after creating it.</summary>
    private async Task<string?> FindAdoptableAsync(NewAccount account, CancellationToken cancellationToken)
    {
        using var found = await api.SendAsync(HttpMethod.Get, $"users?username={Uri.EscapeDataString(account.Username)}&exact=true", null, cancellationToken).ConfigureAwait(false);
        var users = await KeycloakAdminApi.Ensure(found, "find user").Content.ReadFromJsonAsync<JsonArray>(cancellationToken).ConfigureAwait(false);
        var user = users?.SingleOrDefault();
        return IsDisabledOf(user, account) ? user["id"]!.GetValue<string>() : null;
    }

    private static bool IsDisabledOf([NotNullWhen(true)] JsonNode? user, NewAccount account)
    {
        if (user is null || user["enabled"]?.GetValue<bool>() != false)
        {
            return false;
        }

        return KeycloakAttributes.Holds(user["attributes"]?[KeycloakAttributes.Tenant], account.Tenant.ToString());
    }
}
