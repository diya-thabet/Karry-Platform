using System.Net;
using System.Text.Json;
using Karry.Testing;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>What the suites of the module do with their host: companies, their trucks and haulers, and requests.</summary>
internal static class WeighbridgeCalls
{
    public const string Trucks = "/api/v1/weighbridge/trucks";
    public const string Haulers = "/api/v1/weighbridge/haulers";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static Task<HttpResponseMessage> SendAsync(this WeighbridgeHost host, ApiCall call) => host.Client.SendAsync(call, Ct);

    /// <summary>A new company and the token of its administrator.</summary>
    public static async Task<(Guid Tenant, string Token)> CompanyAsync(this WeighbridgeHost host)
    {
        var slug = $"w-{Guid.NewGuid():N}"[..20];
        var tenant = await host.CreatedAsync(ApiCall.Post("/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" }) with { Token = TestTokens.ForPlatformOperator() });
        return (tenant, TestTokens.ForTenant(tenant));
    }

    /// <summary>The ID of what <paramref name="call"/> created.</summary>
    public static async Task<Guid> CreatedAsync(this WeighbridgeHost host, ApiCall call)
    {
        var response = await host.SendAsync(call);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    public static Task<JsonElement> Json(HttpResponseMessage response) => response.JsonAsync(Ct);

    /// <summary>The code of a problem answer.</summary>
    public static Task<string?> Error(HttpResponseMessage response) => response.CodeAsync(Ct);

    public static async Task<IReadOnlyList<JsonElement>> Items(HttpResponseMessage response) => [.. (await Json(response)).GetProperty("items").EnumerateArray()];
}
