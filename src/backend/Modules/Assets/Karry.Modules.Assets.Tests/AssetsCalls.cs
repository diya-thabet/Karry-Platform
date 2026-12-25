using System.Net;
using System.Text.Json;
using Karry.Modules.Assets.Application;
using Karry.Testing;

namespace Karry.Modules.Assets.Tests;

/// <summary>What the suites of the module do with their host: companies, sites, machines and requests.</summary>
internal static class AssetsCalls
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The token of a company's administrator.</summary>
    public static string Admin(Guid tenant) => TestTokens.ForTenant(tenant, "admin-1");

    /// <summary>A valid machine to register, on this site.</summary>
    public static AssetInput Machine(string code, Guid site) =>
        new(code, $"Machine {code}", "excavator", "Caterpillar", "336", " cat0336-xe12 ", null, 2021, new DateOnly(2021, 3, 15), site);

    public static Task<HttpResponseMessage> SendAsync(this AssetsHost host, ApiCall call) => host.Client.SendAsync(call, Ct);

    /// <summary>Sent by the company's administrator.</summary>
    public static Task<HttpResponseMessage> AdminAsync(this AssetsHost host, Guid tenant, ApiCall call) => host.SendAsync(call with { Token = Admin(tenant) });

    /// <summary>A new company.</summary>
    public static async Task<Guid> ProvisionAsync(this AssetsHost host)
    {
        var slug = $"a-{Guid.NewGuid():N}"[..20];
        return await CreatedAsync(await host.SendAsync(ApiCall.Post("/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" }) with { Token = TestTokens.ForPlatformOperator() }));
    }

    public static async Task<Guid> SiteAsync(this AssetsHost host, Guid tenant, string code = "nord") =>
        await CreatedAsync(await host.AdminAsync(tenant, ApiCall.Post("/api/v1/organization/sites", new
        {
            code,
            name = $"Carrière {code}",
            type = "quarry",
            address = new { line = "Route de Bizerte km 12", city = "Tunis", region = (string?)null, postalCode = "1000", country = "TN" },
            location = new { latitude = 36.8045, longitude = 10.0056 },
            boundary = (object?)null,
            timeZone = "Africa/Tunis",
            currency = (string?)null,
        })));

    public static async Task<Guid> RegisterAsync(this AssetsHost host, Guid tenant, AssetInput machine) =>
        await CreatedAsync(await host.AdminAsync(tenant, ApiCall.Post("/api/v1/assets", machine)));

    public static Task<JsonElement> Json(HttpResponseMessage response) => response.JsonAsync(Ct);

    /// <summary>The code of a problem answer.</summary>
    public static Task<string?> Error(HttpResponseMessage response) => response.CodeAsync(Ct);

    public static async Task<IReadOnlyList<JsonElement>> Items(HttpResponseMessage response) => [.. (await Json(response)).GetProperty("items").EnumerateArray()];

    private static async Task<Guid> CreatedAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }
}
