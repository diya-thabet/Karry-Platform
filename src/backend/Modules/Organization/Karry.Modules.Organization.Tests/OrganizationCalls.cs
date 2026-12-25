using System.Net;
using System.Text.Json;
using Karry.Modules.Organization.Application;
using Karry.Testing;
using Npgsql;

namespace Karry.Modules.Organization.Tests;

/// <summary>What the API suites of the module do with their host: companies, sites, requests and reads of the database.</summary>
internal static class OrganizationCalls
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A valid site, to change with <c>with { … }</c>.</summary>
    public static SiteInput Site(string code) => new(
        code, "Carrière Nord", "quarry", new AddressInput("Route de Bizerte km 12", "Tunis", null, "1000", "TN"), new LocationInput(36.8045, 10.0056), null, "Africa/Tunis", null);

    public static Task<HttpResponseMessage> SendAsync(this OrganizationHost host, ApiCall call) => host.Client.SendAsync(call, Ct);

    public static async Task<Guid> ProvisionAsync(this OrganizationHost host)
    {
        var slug = $"o-{Guid.NewGuid():N}"[..20];
        var response = await host.SendAsync(ApiCall.Post("/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" }) with { Token = TestTokens.ForPlatformOperator() });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    public static async Task<Guid> CreateSiteAsync(this OrganizationHost host, string token, SiteInput site)
    {
        var response = await host.SendAsync(ApiCall.Post("/api/v1/organization/sites", site) with { Token = token });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    public static Task<JsonElement> Json(HttpResponseMessage response) => response.JsonAsync(Ct);

    public static async Task<IReadOnlyList<JsonElement>> Items(HttpResponseMessage response) => [.. (await Json(response)).GetProperty("items").EnumerateArray()];

    public static async Task<T> ScalarAsync<T>(this OrganizationHost host, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }
}
