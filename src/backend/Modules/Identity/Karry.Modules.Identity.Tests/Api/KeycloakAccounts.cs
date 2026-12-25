using System.Net.Http.Json;
using System.Text.Json;
using Karry.Testing;

namespace Karry.Modules.Identity.Tests.Api;

/// <summary>What Keycloak holds of a person, read through its admin API.</summary>
internal static class KeycloakAccounts
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The account with this username (e-mail).</summary>
    public static async Task<JsonElement> AccountAsync(this KeycloakServer keycloak, string username) =>
        (await ReadAsync(keycloak, $"users?username={Uri.EscapeDataString(username)}&exact=true"))[0];

    public static async Task<string> AccountIdAsync(this KeycloakServer keycloak, string username) =>
        (await keycloak.AccountAsync(username)).GetProperty("id").GetString()!;

    public static async Task<List<string>> RealmRolesAsync(this KeycloakServer keycloak, string accountId) =>
        [.. (await ReadAsync(keycloak, $"users/{accountId}/role-mappings/realm")).EnumerateArray().Select(r => r.GetProperty("name").GetString()!)];

    private static async Task<JsonElement> ReadAsync(KeycloakServer keycloak, string path)
    {
        using var response = await keycloak.AdminAsync(HttpMethod.Get, path, cancellationToken: Ct);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }
}
