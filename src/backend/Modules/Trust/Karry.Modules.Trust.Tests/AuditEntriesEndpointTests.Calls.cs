using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.Testing;

namespace Karry.Modules.Trust.Tests;

/// <summary>How these tests ask the audit log, and read its pages.</summary>
public sealed partial class AuditEntriesEndpointTests
{
    private async Task<JsonElement> GetJsonAsync(string subject, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.ForTenant(Tenant, subject));
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }

    private static long[] Sequences(JsonElement page) =>
        [.. page.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("sequence").GetInt64())];

    private static JsonElement Entry(JsonElement page, long sequence) =>
        page.GetProperty("entries").EnumerateArray().Single(e => e.GetProperty("sequence").GetInt64() == sequence);

    private async Task<JsonElement> SearchAsync(string subject, string query)
    {
        using var response = await SendAsync(subject, query, Tenant);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }

    private Task<HttpResponseMessage> SendAsync(string subject, string query, Guid tenant)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/audit/entries" + query);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.ForTenant(tenant, subject));
        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
