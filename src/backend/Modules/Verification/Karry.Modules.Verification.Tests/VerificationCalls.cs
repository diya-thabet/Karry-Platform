using System.Globalization;
using System.Net;
using System.Text.Json;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Testing;

namespace Karry.Modules.Verification.Tests;

/// <summary>What the suites of the module ask of the API: a company, its queue, and what comes back.</summary>
internal static class VerificationCalls
{
    public const string Items = "/api/v1/verification/items";
    public const string Policies = "/api/v1/verification/policies";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The token of the company's administrator, who decides unless a test says otherwise.</summary>
    public static string Admin(Guid tenant) => TestTokens.ForTenant(tenant, "admin-1");

    /// <summary>A token of someone who just signed in, for what asks for a recent sign-in.</summary>
    public static string Recent(Guid tenant, string subject) =>
        TestTokens.Create(subject, (TenantResolutionMiddleware.TenantClaim, tenant.ToString()),
            (PermissionMiddleware.AuthTimeClaim, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));

    public static Task<HttpResponseMessage> SendAsync(this VerificationHost host, ApiCall call) => host.Client.SendAsync(call, Ct);

    /// <summary>A new company.</summary>
    public static async Task<Guid> ProvisionAsync(this VerificationHost host)
    {
        var slug = $"v-{Guid.NewGuid():N}"[..20];
        using var response = await host.SendAsync(
            ApiCall.Post("/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" }) with { Token = TestTokens.ForPlatformOperator() });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    /// <summary>The company's queue as its administrator asks for it, with a query string.</summary>
    public static ApiCall Queue(Guid tenant, string query = "") => ApiCall.Get(Items + query) with { Token = Admin(tenant) };

    /// <summary>The body of a page that must be there.</summary>
    public static async Task<JsonElement> PageAsync(this VerificationHost host, ApiCall call)
    {
        using var response = await host.SendAsync(call);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await Json(response);
    }

    /// <summary>The items of a page that must be there.</summary>
    public static async Task<List<JsonElement>> ListAsync(this VerificationHost host, ApiCall call) =>
        [.. (await host.PageAsync(call)).GetProperty("items").EnumerateArray()];

    public static Task<JsonElement> Json(HttpResponseMessage response) => response.JsonAsync(Ct);

    /// <summary>The code of a problem answer.</summary>
    public static Task<string?> CodeOf(HttpResponseMessage response) => response.CodeAsync(Ct);

    public static Guid RecordOf(JsonElement item) => item.GetProperty("recordId").GetGuid();
}
