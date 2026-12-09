using System.Globalization;
using System.Net;
using System.Text.Json;
using Karry.Testing;

namespace Karry.Modules.Fuel.Tests;

/// <summary>A company with a site (on UTC), a tank on it and the attendant's tablet there; the office caller is its tenant admin.</summary>
internal sealed record FuelYard(Person Admin, string Storage, Tablet Tablet)
{
    public Guid Tenant { get; init; }

    public Guid StorageId { get; init; }

    public static async Task<FuelYard> CreateAsync(FuelHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var slug = $"d-{Guid.NewGuid():N}"[..20];
        var platform = new Person(host.Client, TestTokens.ForPlatformOperator());
        var tenant = (await Json(await platform.PostAsync("/api/v1/tenancy/tenants", new { slug, name = slug }))).GetProperty("id").GetGuid();
        var admin = new Person(host.Client, TestTokens.ForTenant(tenant));
        var site = await SiteAsync(admin);
        var storage = await admin.PostAsync("/api/v1/fuel/storages", new { siteId = site, code = "T-01", kind = "tank", product = "diesel", name = "Cuve", capacityLitres = 5000m });
        var id = (await Json(storage)).GetProperty("id").GetGuid();
        return new FuelYard(admin, $"/api/v1/fuel/storages/{id}", host.Tablet(tenant, site)) { Tenant = tenant, StorageId = id };
    }

    /// <summary>A portal caller of the company who signed in just now (the step-up a decision asks for).</summary>
    public static Person SignedIn(FuelHost host, Guid tenant, string subject)
    {
        ArgumentNullException.ThrowIfNull(host);
        return new Person(host.Client, TestTokens.Create(subject, ("tenant_id", tenant.ToString()), ("auth_time", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture))));
    }

    public static async Task<Guid> SiteAsync(Person admin)
    {
        ArgumentNullException.ThrowIfNull(admin);
        var code = $"S{Guid.NewGuid():N}"[..8].ToUpperInvariant();
        var response = await admin.PostAsync("/api/v1/organization/sites", new
        {
            code,
            name = $"Carrière {code}",
            type = "quarry",
            address = new { line = "Route de Bizerte km 12", city = "Tunis", region = (string?)null, postalCode = "1000", country = "TN" },
            location = new { latitude = 36.8045, longitude = 10.0056 },
            boundary = (object?)null,
            timeZone = "UTC",
            currency = (string?)null,
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    public static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.Clone();
    }
}
