using System.Net;
using static Karry.Host.IntegrationTests.FuelPayloads;

namespace Karry.Host.IntegrationTests;

/// <summary>
/// P3.9 "done when" on the real upload path: the four signed fuel commands (a dip, a delivery, a co-signed refuel, an
/// other use) go through <c>POST /sync/batches</c> in one batch, each handled in the upload's transaction by the real
/// host (Sync, Trust, Fuel, Assets, Identity together), and the portal reads them back. Handlers run in the Host, not in
/// the Workers, so the Host is where a missing registration would show.
/// </summary>
[Trait("Story", "US-P3-FUEL-03")]
public sealed class FuelSyncUploadTests(SyncHost host) : IClassFixture<SyncHost>
{
    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-023")]
    public async Task The_four_signed_fuel_commands_go_through_one_upload_and_the_portal_reads_them()
    {
        var company = await host.CompanyAsync("fuel");
        var admin = host.Admin(company);
        var storage = await StorageWithTableAsync(host, admin, company.North);
        using var tablet = await host.TabletAsync(company);
        host.Clock.Advance(TimeSpan.FromMinutes(30));
        var at = host.Clock.GetUtcNow().AddMinutes(-2);
        var commands = new[]
        {
            Command(tablet, 1, "fuel.dip.record.v1", Signed(tablet, "fuel.dip", "dipId", Dip(storage, at), company.Operator)),
            Command(tablet, 2, "fuel.delivery.record.v1", Signed(tablet, "fuel.delivery", "deliveryId", Delivery(storage, at), company.Operator)),
            Command(tablet, 3, "fuel.dispense.record.v1", CoSigned(tablet, Dispense(storage, company.Excavator, at), company.Operator, company.Roaming)),
            Command(tablet, 4, "fuel.other_use.record.v1", Signed(tablet, "fuel.other_use", "otherUseId", OtherUse(storage, at), company.Operator)),
        };

        var upload = await ReadAsync(await tablet.SendAsync(HttpMethod.Post, "/api/v1/sync/batches", new { commands }), HttpStatusCode.OK);

        var statuses = upload.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("status").GetString()).ToList();
        statuses.Should().HaveCount(4).And.NotContain("rejected", upload.ToString());
        foreach (var (collection, marker) in new[] { ("dips", "dipCm"), ("deliveries", "deliveredLitres"), ("dispenses", "totalizerAfter"), ("other-uses", "counterparty") })
        {
            var read = await ReadAsync(await host.SendAsync(HttpMethod.Get, $"/api/v1/fuel/storages/{storage}/{collection}", admin), HttpStatusCode.OK);
            read.GetProperty("items").EnumerateArray().Should().ContainSingle(collection).Which.TryGetProperty(marker, out _).Should().BeTrue(collection);
        }

        var again = await ReadAsync(await tablet.SendAsync(HttpMethod.Post, "/api/v1/sync/batches", new { commands }), HttpStatusCode.OK);
        again.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("status").GetString()).Should().OnlyContain(s => s == "duplicate");
    }
}
