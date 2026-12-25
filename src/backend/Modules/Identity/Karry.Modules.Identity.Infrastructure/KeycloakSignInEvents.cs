using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Karry.Modules.Identity.Application;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Identity.Infrastructure;

/// <summary><see cref="ISignInEventSource"/> over the realm's event store.</summary>
internal sealed class KeycloakSignInEvents(KeycloakAdminApi api) : ISignInEventSource
{
    public async Task<IReadOnlyList<KeycloakSignInEvent>> ReadFailuresAsync(DateTimeOffset from, int first, int max, CancellationToken cancellationToken)
    {
        using var response = await api.SendAsync(HttpMethod.Get,
            $"events?type=LOGIN_ERROR&dateFrom={from.ToUnixTimeMilliseconds()}&direction=asc&first={first}&max={max}", null, cancellationToken).ConfigureAwait(false);
        var events = await KeycloakAdminApi.Ensure(response, "read events").Content.ReadFromJsonAsync<JsonArray>(cancellationToken).ConfigureAwait(false) ?? [];
        return [.. events.Where(e => e is not null).Select(e => new KeycloakSignInEvent(
            Guid.Parse(e!["id"]!.GetValue<string>()),
            DateTimeOffset.FromUnixTimeMilliseconds(e["time"]!.GetValue<long>()),
            e["error"]?.GetValue<string>(),
            e["userId"]?.GetValue<string>(),
            e["ipAddress"]?.GetValue<string>()))];
    }

    public async Task<TenantId?> TenantOfAsync(string subject, CancellationToken cancellationToken)
    {
        using var response = await api.SendAsync(HttpMethod.Get, $"users/{Uri.EscapeDataString(subject)}", null, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        var user = await KeycloakAdminApi.Ensure(response, "read user").Content.ReadFromJsonAsync<JsonObject>(cancellationToken).ConfigureAwait(false);
        var value = user?["attributes"]?[KeycloakAttributes.Tenant]?.AsArray().FirstOrDefault()?.GetValue<string>();
        return Guid.TryParseExact(value, "D", out var tenant) && tenant != Guid.Empty ? new TenantId(tenant) : null;
    }
}
