using System.Globalization;
using System.Net;
using System.Text.Json;
using Karry.Testing;

namespace Karry.Modules.Sales.Tests;

/// <summary>What the suites of the module do with their host: companies, their sites, materials and products, and requests.</summary>
internal static class SalesCalls
{
    public const string Customers = "/api/v1/sales/customers";
    public const string Products = "/api/v1/sales/products";
    public const string PriceLists = "/api/v1/sales/price-lists";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static Task<HttpResponseMessage> SendAsync(this SalesHost host, ApiCall call) => host.Client.SendAsync(call, Ct);

    /// <summary>A new company and the token of its administrator.</summary>
    public static async Task<(Guid Tenant, string Token)> CompanyAsync(this SalesHost host)
    {
        var slug = $"s-{Guid.NewGuid():N}"[..20];
        var tenant = await host.CreatedAsync(TestTokens.ForPlatformOperator(), ApiCall.Post("/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" }));
        return (tenant, TestTokens.ForTenant(tenant));
    }

    public static Task<Guid> SiteAsync(this SalesHost host, string token, string code) =>
        host.CreatedAsync(token, ApiCall.Post("/api/v1/organization/sites", new
        {
            code,
            name = $"Carrière {code}",
            type = "quarry",
            address = new { line = "Route de Bizerte km 12", city = "Tunis", region = (string?)null, postalCode = "1000", country = "TN" },
            location = new { latitude = 36.8045, longitude = 10.0056 },
            boundary = (object?)null,
            timeZone = "Africa/Tunis",
            currency = (string?)null,
        }));

    /// <summary>A fraction the company sells.</summary>
    public static Task<Guid> FractionAsync(this SalesHost host, string token, string code) => host.CreatedAsync(token, Material(code, sold: true));

    /// <summary>The rock the company blasts: a material that is not sold.</summary>
    public static Task<Guid> RawRockAsync(this SalesHost host, string token) => host.CreatedAsync(token, Material("ROCK", sold: false));

    public static Task<Guid> ProductAsync(this SalesHost host, string token, object product) => host.CreatedAsync(token, ApiCall.Post(Products, product));

    /// <summary>The ID of what <paramref name="call"/> created.</summary>
    public static async Task<Guid> CreatedAsync(this SalesHost host, string token, ApiCall call)
    {
        var response = await host.SendAsync(call with { Token = token });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    public static Task<JsonElement> Json(HttpResponseMessage response) => response.JsonAsync(Ct);

    /// <summary>The code of a problem answer.</summary>
    public static Task<string?> Error(HttpResponseMessage response) => response.CodeAsync(Ct);

    public static async Task<IReadOnlyList<JsonElement>> Items(HttpResponseMessage response) => [.. (await Json(response)).GetProperty("items").EnumerateArray()];

    private static ApiCall Material(string code, bool sold) => ApiCall.Post("/api/v1/materials", new
    {
        code,
        name = $"Matériau {code}",
        kind = sold ? "product" : "raw-rock",
        densities = new { loose = 1.50m, compacted = 1.75m, moisture = 0.02m },
        effectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    });
}
