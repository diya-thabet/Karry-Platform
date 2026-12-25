using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace Karry.Modules.Identity.Infrastructure;

/// <summary>
/// The realm's admin REST API, called as the <c>karry-identity</c> service account. Its token is cached until shortly
/// before it expires.
/// </summary>
internal sealed class KeycloakAdminApi(HttpClient http, IOptions<KeycloakOptions> options, TimeProvider clock) : IDisposable
{
    private readonly SemaphoreSlim tokenLock = new(1, 1);
    private string? token;
    private DateTimeOffset tokenExpires;

    public KeycloakOptions Options => options.Value;

    public void Dispose()
    {
        tokenLock.Dispose();
        http.Dispose();
    }

    public static HttpResponseMessage Ensure(HttpResponseMessage response, string operation) =>
        response.IsSuccessStatusCode ? response : throw new HttpRequestException($"Keycloak {operation} failed: {(int)response.StatusCode}.", null, response.StatusCode);

    public static async Task<HttpRequestException> FailureAsync(HttpResponseMessage response, string operation, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return new HttpRequestException($"Keycloak {operation} failed: {(int)response.StatusCode} {body[..Math.Min(body.Length, 200)]}", null, response.StatusCode);
    }

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        var baseUrl = Options.BaseUrl ?? throw new InvalidOperationException($"{KeycloakOptions.Section}:BaseUrl is not configured.");
        using var request = new HttpRequestMessage(method, new Uri(baseUrl, $"admin/realms/{Options.Realm}/{path}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(cancellationToken).ConfigureAwait(false));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }

        return await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> TokenAsync(CancellationToken cancellationToken)
    {
        await tokenLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (token is not null && clock.GetUtcNow() < tokenExpires)
            {
                return token;
            }

            using var response = await http.PostAsync(new Uri(Options.BaseUrl!, $"realms/{Options.Realm}/protocol/openid-connect/token"),
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials",
                    ["client_id"] = Options.ClientId,
                    ["client_secret"] = Options.ClientSecret ?? throw new InvalidOperationException($"{KeycloakOptions.Section}:ClientSecret is not configured."),
                }), cancellationToken).ConfigureAwait(false);
            var body = await Ensure(response, "service-account token").Content.ReadFromJsonAsync<JsonObject>(cancellationToken).ConfigureAwait(false);
            token = body!["access_token"]!.GetValue<string>();
            tokenExpires = clock.GetUtcNow().AddSeconds(body["expires_in"]!.GetValue<int>() - 30);
            return token;
        }
        finally
        {
            tokenLock.Release();
        }
    }
}
