using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Weighbridge.Application;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>The demo seed of a weighbridge's trucks (P3.5 slice 9a): registered with their tare and payload, active, once.</summary>
[Trait("Story", "US-P3-WB-01")]
public sealed class DemoTrucksTests(WeighbridgeHost host) : IClassFixture<WeighbridgeHost>
{
    private static readonly TruckInput[] Demo =
    [
        new("RC-2741-B", HaulerId: null, new TareInput(14_250m, new DateOnly(2026, 1, 15), "weighed"), MaxPayloadKg: 26_000m, Axles: "3"),
        new("RC-3315-C", HaulerId: null, new TareInput(12_800m, new DateOnly(2026, 1, 15), "weighed"), MaxPayloadKg: 22_000m, Axles: "2+3"),
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Registers_the_trucks_active_with_their_tare_once()
    {
        var tenant = await TenantAsync();

        (await SeedAsync(tenant)).Should().Be(2);
        (await SeedAsync(tenant)).Should().Be(0, "a company that has trucks is left as it is");

        await using var scope = host.Services.CreateAsyncScope();
        DemoCaller.ActAsTenantAdmin(scope.ServiceProvider, new TenantId(tenant));
        var trucks = (await scope.ServiceProvider.GetRequiredService<TruckOperations>().SearchAsync(plate: null, status: "active", haulerId: null, Ct)).Value;
        trucks.Select(t => (t.Plate, t.Tare?.Kg)).Should().BeEquivalentTo([("RC-2741-B", (decimal?)14_250m), ("RC-3315-C", (decimal?)12_800m)]);
    }

    private async Task<int> SeedAsync(Guid tenant)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DemoTrucksSeeder>().SeedAsync(new TenantId(tenant), Demo, Ct);
    }

    private async Task<Guid> TenantAsync()
    {
        var slug = $"t-{Guid.NewGuid():N}"[..20];
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/tenancy/tenants") { Content = JsonContent.Create(new { slug, name = $"Carrière {slug}" }) };
        request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        request.Headers.Authorization = new("Bearer", TestTokens.ForPlatformOperator());
        using var response = await host.Client.SendAsync(request, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("id").GetGuid();
    }
}
