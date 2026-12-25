using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;

namespace Karry.Testing;

/// <summary>
/// A request to the API under test, sent by <see cref="ApiCalls.SendAsync"/>. A write carries a new idempotency key
/// each time it is sent, unless the test gives one.
/// </summary>
public sealed record ApiCall
{
    public required HttpMethod Method { get; init; }

    public required string Path { get; init; }

    /// <summary>The caller's token; without one the request is anonymous.</summary>
    public string? Token { get; init; }

    /// <summary>Sent as JSON, or as it is when it is an <see cref="HttpContent"/>.</summary>
    public object? Body { get; init; }

    /// <summary>The <c>If-Match</c> header, sent as written (a malformed one too).</summary>
    public string? IfMatch { get; init; }

    public string? IdempotencyKey { get; init; }

    /// <summary>The address the request is sent to, when it matters (<c>Host</c>).</summary>
    public string? Address { get; init; }

    /// <summary>The support session an operator works in: company and session (<c>Karry-Support-Session</c>).</summary>
    public string? SupportSession { get; init; }

    public static ApiCall Get(string path) => new() { Method = HttpMethod.Get, Path = path };

    public static ApiCall Post(string path, object? body = null) => new() { Method = HttpMethod.Post, Path = path, Body = body };

    public static ApiCall Put(string path, object? body = null) => new() { Method = HttpMethod.Put, Path = path, Body = body };

    public static ApiCall Delete(string path) => new() { Method = HttpMethod.Delete, Path = path };

    internal HttpRequestMessage ToRequest()
    {
        var request = new HttpRequestMessage(Method, Path) { Content = Body as HttpContent ?? (Body is null ? null : JsonContent.Create(Body)) };
        request.Headers.Host = Address;
        if (!string.IsNullOrEmpty(Token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        }

        if (IfMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", IfMatch);
        }

        if (SupportSession is not null)
        {
            request.Headers.Add("Karry-Support-Session", SupportSession);
        }

        if (Method != HttpMethod.Get)
        {
            request.Headers.Add(IdempotencyOptions.HeaderName, IdempotencyKey ?? Guid.NewGuid().ToString());
        }

        return request;
    }
}

/// <summary>Sends an <see cref="ApiCall"/> and reads the answer.</summary>
public static class ApiCalls
{
    public static async Task<HttpResponseMessage> SendAsync(this HttpClient client, ApiCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(call);
        using var request = call.ToRequest();
        return await client.SendAsync(request, cancellationToken);
    }

    /// <summary>The answer's JSON; another status than expected fails the test with what the server said.</summary>
    public static async Task<JsonElement> ReadAsync(this HttpClient client, ApiCall call, HttpStatusCode expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        using var response = await client.SendAsync(call, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != expected)
        {
            throw new InvalidOperationException(
                $"{call.Method} {call.Path}: expected {(int)expected}, got {(int)response.StatusCode} " +
                await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        }

        return await response.JsonAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<JsonElement> JsonAsync(this HttpResponseMessage response, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);
        return await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
    }

    /// <summary>The <c>code</c> of a problem answer.</summary>
    public static async Task<string?> CodeAsync(this HttpResponseMessage response, CancellationToken cancellationToken) =>
        (await response.JsonAsync(cancellationToken)).GetProperty("code").GetString();
}
