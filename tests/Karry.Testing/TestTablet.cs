using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;

namespace Karry.Testing;

/// <summary>
/// A field tablet as the field app is (ADR-0028 §2–§3): a P-256 key that signs its enrollment proof and every request
/// (<c>Authorization: Device &lt;compact JWS ES256&gt;</c>), issued by <paramref name="now"/> (the server's clock in tests).
/// </summary>
public sealed class TestTablet(HttpClient client, Func<DateTimeOffset> now) : IDisposable
{
    public const string Devices = "/api/v1/identity/devices";

    /// <summary>The key it signs with.</summary>
    internal TabletSigningKey Key { get; } = new();

    public Guid Id { get; private set; }

    public Guid Tenant { get; private set; }

    public Guid Site { get; private set; }

    /// <summary>The per-tablet PIN key the server sent at enrollment (base64).</summary>
    public string PinKey { get; private set; } = string.Empty;

    /// <summary>The tablet's public key (P-256 point), as a fake device directory gives it to the API.</summary>
    public (byte[] X, byte[] Y) PublicKey => Key.PublicKey;

    /// <summary>
    /// A tablet already enrolled in <paramref name="tenant"/> on <paramref name="site"/>, for a host without the Identity
    /// module: register its <see cref="PublicKey"/> in the host's device directory.
    /// </summary>
    public static TestTablet Enrolled(HttpClient client, Func<DateTimeOffset> now, Guid tenant, Guid site) =>
        new(client, now) { Id = Guid.CreateVersion7(), Tenant = tenant, Site = site };

    public async Task<HttpResponseMessage> EnrollAsync(string slug, string code, TabletSigningKey? proofKey = null)
    {
        var response = await SendWithAsync(HttpMethod.Post, $"{Devices}/enroll", null, new
        {
            tenant = slug,
            code,
            publicKey = new { kty = "EC", crv = "P-256", x = Base64Url.EncodeToString(PublicKey.X), y = Base64Url.EncodeToString(PublicKey.Y) },
            proof = (proofKey ?? Key).Sign(Encoding.UTF8.GetBytes($"karry-enroll:{code}")),
            name = "Tablette pesage",
            model = "Galaxy Tab A9",
            platform = "Android 14",
            appVersion = "1.0.0",
        }).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Created)
        {
            var body = await response.Content.ReadFromJsonAsync<JsonElement>().ConfigureAwait(false);
            Id = body.GetProperty("deviceId").GetGuid();
            Tenant = body.GetProperty("tenantId").GetGuid();
            Site = body.GetProperty("siteId").GetGuid();
            PinKey = body.GetProperty("pinKey").GetString()!;
        }

        return response;
    }

    public Task<HttpResponseMessage> UnlockAsync(string employeeId, string pin) =>
        SendAsync(HttpMethod.Post, $"{Devices}/unlock", new { employeeId, pin });

    /// <summary>A device-signed request; the assertion's path is <paramref name="path"/> without its query.</summary>
    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(path);
        return SendWithAsync(method, path, this.Assertion(method.Method, path.Split('?')[0]), body);
    }

    /// <summary>The server's clock, by which the tablet dates what it sends.</summary>
    internal DateTimeOffset Now => now();

    public void Dispose() => Key.Dispose();

    /// <summary>A request with an assertion made by the test, or without one.</summary>
    public async Task<HttpResponseMessage> SendWithAsync(HttpMethod method, string path, string? assertion, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (assertion is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Device", assertion);
        }

        request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request).ConfigureAwait(false);
    }
}
