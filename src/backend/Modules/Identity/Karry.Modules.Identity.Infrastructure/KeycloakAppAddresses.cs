using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Karry.Modules.Identity.Infrastructure;

/// <summary>
/// The addresses the portal client accepts in Keycloak (redirect URIs, web origins, redirect after sign-out). Updated
/// read-modify-write: serialized within the process, and verified and retried against another process's concurrent
/// update (two workers provisioning tenants at the same moment).
/// </summary>
internal sealed class KeycloakAppAddresses(KeycloakAdminApi api, IKeycloakClientLock? processes = null)
{
    /// <summary>
    /// One lock per Keycloak realm for every adapter in the process (a host can build more than one); <c>processes</c>
    /// serializes the processes between them.
    /// </summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ClientLocks = new(StringComparer.Ordinal);

    public async Task AllowAsync(Uri address, CancellationToken cancellationToken)
    {
        var inProcess = ClientLocks.GetOrAdd($"{api.Options.BaseUrl}|{api.Options.Realm}", _ => new SemaphoreSlim(1, 1));
        await inProcess.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (processes is null)
            {
                await AllowLockedAsync(address, cancellationToken).ConfigureAwait(false);
                return;
            }

            await using (await processes.AcquireAsync(cancellationToken).ConfigureAwait(false))
            {
                await AllowLockedAsync(address, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            inProcess.Release();
        }
    }

    private async Task AllowLockedAsync(Uri address, CancellationToken cancellationToken)
    {
        var clientId = api.Options.PortalClientId;
        var origin = address.GetLeftPart(UriPartial.Authority);
        var redirect = $"{origin}/*";
        for (var attempt = 1; ; attempt++)
        {
            var client = await FindClientAsync(clientId, cancellationToken).ConfigureAwait(false);
            if (KeycloakAttributes.Holds(client["redirectUris"], redirect) && KeycloakAttributes.Holds(client["webOrigins"], origin))
            {
                return;
            }

            if (attempt > 5)
            {
                throw new InvalidOperationException($"Could not add {origin} to Keycloak client {clientId} (concurrent updates).");
            }

            Append(client, "redirectUris", redirect);
            Append(client, "webOrigins", origin);
            client["attributes"] = WithLogoutRedirect(client["attributes"] as JsonObject ?? [], redirect);
            using var updated = await api.SendAsync(HttpMethod.Put, $"clients/{client["id"]!.GetValue<string>()}", client, cancellationToken).ConfigureAwait(false);
            KeycloakAdminApi.Ensure(updated, "update client");
        }
    }

    private async Task<JsonObject> FindClientAsync(string clientId, CancellationToken cancellationToken)
    {
        using var found = await api.SendAsync(HttpMethod.Get, $"clients?clientId={Uri.EscapeDataString(clientId)}", null, cancellationToken).ConfigureAwait(false);
        var clients = await KeycloakAdminApi.Ensure(found, "find client").Content.ReadFromJsonAsync<JsonArray>(cancellationToken).ConfigureAwait(false);
        return clients?.SingleOrDefault()?.AsObject() ?? throw new InvalidOperationException($"Keycloak client {clientId} does not exist.");
    }

    /// <summary>The redirect after sign-out, added to the '##'-separated list when missing.</summary>
    private static JsonObject WithLogoutRedirect(JsonObject attributes, string redirect)
    {
        var logout = attributes["post.logout.redirect.uris"]?.GetValue<string>();
        if (logout is null || !logout.Split("##").Contains(redirect))
        {
            attributes["post.logout.redirect.uris"] = string.IsNullOrEmpty(logout) ? redirect : $"{logout}##{redirect}";
        }

        return attributes;
    }

    private static void Append(JsonObject client, string property, string value)
    {
        var list = client[property] as JsonArray ?? [];
        if (!KeycloakAttributes.Holds(list, value))
        {
            list.Add(value);
        }

        client[property] = list;
    }
}
