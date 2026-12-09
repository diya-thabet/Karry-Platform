using System.Net.Http.Headers;
using System.Net.Http.Json;
using Karry.BuildingBlocks.Idempotency;

namespace Karry.Modules.Fuel.Tests;

/// <summary>An address of the API under test.</summary>
public readonly record struct Route(string Path)
{
    public static implicit operator Route(string path) => new(path);
}

/// <summary>One signed-in person calling the API; every write carries its own idempotency key.</summary>
internal sealed class Person(HttpClient client, string token)
{
    public Task<HttpResponseMessage> GetAsync(Route route) => SendAsync(new HttpRequestMessage(HttpMethod.Get, route.Path));

    public Task<HttpResponseMessage> PostAsync(Route route, object? body = null) => WriteAsync(new HttpRequestMessage(HttpMethod.Post, route.Path), body);

    /// <summary>A change, from the version read when <paramref name="ifMatch"/> is given.</summary>
    public Task<HttpResponseMessage> PutAsync(Route route, object body, EntityTag? ifMatch = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, route.Path);
        if (ifMatch is { } tag)
        {
            request.Headers.TryAddWithoutValidation("If-Match", tag.Value);
        }

        return WriteAsync(request, body);
    }

    private Task<HttpResponseMessage> WriteAsync(HttpRequestMessage request, object? body)
    {
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType());
        }

        request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        return SendAsync(request);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
    {
        using (request)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return await client.SendAsync(request, TestContext.Current.CancellationToken);
        }
    }
}

/// <summary>A record's version as the API gave it.</summary>
public readonly record struct EntityTag(string Value);
