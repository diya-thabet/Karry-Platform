using System.Net;
using System.Text.Json;
using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Fuel.Application;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Fuel.Tests;

/// <summary>
/// The demo seed's diesel tank (P3.9 slice 9b): one tank on the named site with its calibration table in force, through
/// the real operations as the seed's Tenant Admin, once; the portal reads it and the table gives litres for a dip.
/// </summary>
[Trait("Story", "US-P3-FUEL-01")]
public sealed class DemoFuelTests(FuelHost host) : IClassFixture<FuelHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Seeds_a_tank_with_its_table_on_the_site_once()
    {
        var slug = $"d-{Guid.NewGuid():N}"[..20];
        var platform = new Person(host.Client, TestTokens.ForPlatformOperator());
        var created = await platform.PostAsync("/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var tenant = (await Json(created)).GetProperty("id").GetGuid();
        var admin = new Person(host.Client, TestTokens.ForTenant(tenant));
        var site = await admin.PostAsync("/api/v1/organization/sites", new
        {
            code = "CAR-KAK",
            name = "Carrière de Kakoulima",
            type = "quarry",
            address = new { line = "Route de Dubréka", city = "Dubréka", region = "Kindia", postalCode = (string?)null, country = "GN" },
            location = new { latitude = 9.79, longitude = -13.43 },
            boundary = (object?)null,
            timeZone = "Africa/Conakry",
            currency = (string?)null,
        });
        site.StatusCode.Should().Be(HttpStatusCode.Created);

        (await SeedAsync(tenant)).Should().Be(1);
        (await SeedAsync(tenant)).Should().Be(0, "a company that has a storage is left as it is");

        var storages = (await Json(await admin.GetAsync("/api/v1/fuel/storages"))).GetProperty("items");
        var tank = storages.EnumerateArray().Should().ContainSingle().Which;
        tank.GetProperty("code").GetString().Should().Be("CUV-01");
        tank.GetProperty("capacityLitres").GetDecimal().Should().Be(20_000m);
        var dip = await Json(await admin.GetAsync($"/api/v1/fuel/storages/{tank.GetProperty("id").GetGuid()}/litres?dipCm=42.5"));
        dip.GetProperty("litres").GetDecimal().Should().Be(4250m, "the demo table is 100 L a centimetre");
    }

    private async Task<int> SeedAsync(Guid tenant)
    {
        await using var scope = host.Services.CreateAsyncScope();
        DemoCaller.ActAsTenantAdmin(scope.ServiceProvider, new TenantId(tenant));
        return await scope.ServiceProvider.GetRequiredService<DemoFuelSeeder>().SeedAsync("CAR-KAK", Ct);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
}
