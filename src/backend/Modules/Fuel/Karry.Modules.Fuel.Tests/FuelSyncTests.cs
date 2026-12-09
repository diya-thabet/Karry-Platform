using System.Text.Json;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Fuel.Tests;

/// <summary>The tanks and their tables a tablet pulls (P3.9, ADR-0046): its site's active storages, nothing of another site, removes when one leaves.</summary>
[Trait("Story", "US-P3-FUEL-04")]
public sealed class FuelSyncTests(FuelHost host) : IClassFixture<FuelHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_tablet_gets_its_site_s_active_storages_and_tables_then_the_changes_and_removes()
    {
        var platform = new Person(host.Client, TestTokens.ForPlatformOperator());
        var slug = $"y-{Guid.NewGuid():N}"[..20];
        var tenant = (await Json(await platform.PostAsync("/api/v1/tenancy/tenants", new { slug, name = slug }))).GetProperty("id").GetGuid();
        var admin = new Person(host.Client, TestTokens.ForTenant(tenant));
        var here = await DipCommandTests.SiteAsync(admin);
        var there = await DipCommandTests.SiteAsync(admin);
        var tank = await StorageAsync(admin, here, "T-01");
        await StorageAsync(admin, there, "T-02");
        (await admin.PostAsync($"/api/v1/fuel/storages/{tank}/calibrations", new { effectiveFrom = "2026-01-02", csv = "0;0\n100;1000.5" })).EnsureSuccessStatusCode();

        var snapshot = await PullAsync(tenant, here, null);

        snapshot["fuelStorages"].Upserts.Select(u => u.GetProperty("code").GetString()).Should().Equal("T-01");
        var row = snapshot["fuelStorages"].Upserts.Single();
        (row.GetProperty("kind").GetString(), row.GetProperty("product").GetString(), row.GetProperty("capacityLitres").GetDecimal()).Should().Be(("tank", "diesel", 5000m));
        snapshot["fuelCalibrations"].Upserts.Single().GetRawText().Should().Contain("[\"100\",\"1000.5\"]").And.Contain("\"effectiveFrom\":\"2026-01-02\"");

        await Task.Delay(100, Ct);
        var since = DateTimeOffset.UtcNow;
        await Task.Delay(100, Ct);
        (await admin.PostAsync($"/api/v1/fuel/storages/{tank}/calibrations", new { effectiveFrom = DateTime.UtcNow.ToString("yyyy-MM-dd"), csv = "0;0\n100;990" })).EnsureSuccessStatusCode();
        var added = await PullAsync(tenant, here, since);
        added["fuelCalibrations"].Upserts.Should().ContainSingle().Which.GetProperty("number").GetInt32().Should().Be(2);

        await admin.PostAsync($"/api/v1/fuel/storages/{tank}/archive");
        var gone = await PullAsync(tenant, here, since);
        gone["fuelStorages"].Removes.Should().Equal(tank);
        gone["fuelCalibrations"].Upserts.Should().BeEmpty();
        gone["fuelCalibrations"].Removes.Should().HaveCount(2);
        (await PullAsync(tenant, here, null))["fuelStorages"].Upserts.Should().BeEmpty();
    }

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private sealed record Pulled(IReadOnlyList<JsonElement> Upserts, IReadOnlyList<Guid> Removes);

    private async Task<Dictionary<string, Pulled>> PullAsync(Guid tenant, Guid site, DateTimeOffset? since)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        var changes = new List<SyncDelta>();
        foreach (var source in scope.ServiceProvider.GetServices<ISyncSource>())
        {
            changes.AddRange(await source.ChangesAsync(new SyncScope(Guid.CreateVersion7(), site), since, Ct));
        }

        return changes.ToDictionary(
            d => d.Name,
            d => new Pulled([.. d.Upserts.Select(u => JsonSerializer.SerializeToElement(u, Web))], d.Removes));
    }

    private static async Task<Guid> StorageAsync(Person admin, Guid site, string code) =>
        (await Json(await admin.PostAsync("/api/v1/fuel/storages", new { siteId = site, code, kind = "tank", product = "diesel", name = "Cuve", capacityLitres = 5000m }))).GetProperty("id").GetGuid();

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
}
