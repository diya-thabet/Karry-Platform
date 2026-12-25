using System.Globalization;
using System.Net;
using System.Text.Json;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Testing;

namespace Karry.Modules.Integrity.Tests;

/// <summary>What the suites ask of the host over HTTP: a company, its flags, and the tokens of its people.</summary>
internal static class IntegrityCalls
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The token of a company administrator who signed in long ago.</summary>
    public static string Admin(Guid tenant) => TestTokens.ForTenant(tenant, "admin-1");

    /// <summary>The token of someone who has just signed in.</summary>
    public static string Recent(Guid tenant, string subject) => TestTokens.Create(
        subject,
        (TenantResolutionMiddleware.TenantClaim, tenant.ToString()),
        (PermissionMiddleware.AuthTimeClaim, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));

    public static Task<HttpResponseMessage> SendAsync(this IntegrityHost host, ApiCall call) => host.Client.SendAsync(call, Ct);

    /// <summary>A new company.</summary>
    public static async Task<Guid> ProvisionAsync(this IntegrityHost host)
    {
        var slug = $"i-{Guid.NewGuid():N}"[..20];
        using var response = await host.SendAsync(
            ApiCall.Post("/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" }) with { Token = TestTokens.ForPlatformOperator() });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.JsonAsync(Ct)).GetProperty("id").GetGuid();
    }

    /// <summary>The flags of the search <paramref name="query"/> (<c>?status=all</c>) as the holder of the token reads them.</summary>
    public static Task<HttpResponseMessage> FlagsAsync(this IntegrityHost host, string token, string query) =>
        host.SendAsync(ApiCall.Get("/api/v1/integrity/flags" + query) with { Token = token });

    public static async Task<List<JsonElement>> ItemsAsync(this HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return [.. (await response.JsonAsync(Ct)).GetProperty("items").EnumerateArray()];
    }
}
