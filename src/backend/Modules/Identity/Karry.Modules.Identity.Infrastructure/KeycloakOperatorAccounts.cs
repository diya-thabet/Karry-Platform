using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Karry.Modules.Identity.Application;

namespace Karry.Modules.Identity.Infrastructure;

/// <summary><see cref="IDemoOperatorAccounts"/> over the Keycloak admin API (local and demo environments only).</summary>
internal sealed class KeycloakOperatorAccounts(KeycloakAdminApi api, IIdentityProvider accounts) : IDemoOperatorAccounts
{
    public async Task<string> EnsureOperatorAsync(DemoOperator account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        var email = account.Email;
        using var created = await api.SendAsync(HttpMethod.Post, "users", new
        {
            username = email,
            email,
            emailVerified = true,
            firstName = account.FirstName,
            lastName = account.LastName,
            enabled = true,
            attributes = new Dictionary<string, string[]> { [KeycloakAttributes.PlatformRole] = ["operator"] },
            credentials = new[] { new { type = "password", value = account.Password, temporary = false } },
        }, cancellationToken).ConfigureAwait(false);
        string subject;
        if (created.StatusCode == HttpStatusCode.Conflict)
        {
            using var found = await api.SendAsync(HttpMethod.Get, $"users?username={Uri.EscapeDataString(email)}&exact=true", null, cancellationToken).ConfigureAwait(false);
            var user = (await KeycloakAdminApi.Ensure(found, "find operator").Content.ReadFromJsonAsync<JsonArray>(cancellationToken).ConfigureAwait(false))?.SingleOrDefault();
            if (!IsOperatorAccount(user))
            {
                throw new InvalidOperationException($"{email} exists in Keycloak but is not a Karry operator: it is left as it is.");
            }

            subject = user["id"]!.GetValue<string>();
        }
        else
        {
            subject = KeycloakAdminApi.Ensure(created, "create operator").Headers.Location!.Segments[^1];
        }

        await accounts.SetMfaRequiredAsync(subject, required: true, cancellationToken).ConfigureAwait(false);
        return subject;
    }

    /// <summary>A Karry operator: the platform role, and no tenant.</summary>
    private static bool IsOperatorAccount([NotNullWhen(true)] JsonNode? user)
    {
        if (user is null || !KeycloakAttributes.Holds(user["attributes"]?[KeycloakAttributes.PlatformRole], "operator"))
        {
            return false;
        }

        return user["attributes"]?[KeycloakAttributes.Tenant] is null;
    }
}
