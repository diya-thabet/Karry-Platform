using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.Testing;
using static Karry.Host.IntegrationTests.FuelPayloads;

namespace Karry.Host.IntegrationTests;

/// <summary>
/// P4.7 on the real upload path: an operator's signed breakdown goes through <c>POST /sync/batches</c>, is handled in the
/// upload's transaction by the real host (Sync, Trust, Maintenance, Assets, Identity together) and the portal reads the
/// work order it made. A missing registration of the handler would show here.
/// </summary>
[Trait("Story", "US-P4-MNT-08")]
public sealed class MaintenanceSyncTests(SyncHost host) : IClassFixture<SyncHost>
{
    private const string Type = "maintenance.breakdown.report.v1";

    private static JsonObject Breakdown(Guid asset, DateTimeOffset at, bool stopped = true) => new()
    {
        ["breakdownId"] = Guid.CreateVersion7().ToString(),
        ["assetId"] = asset.ToString(),
        ["description"] = "Fuite d'huile hydraulique sous la flèche",
        ["machineStopped"] = stopped,
        ["reportedAt"] = Instant(at),
        ["photo"] = Photo('e'),
    };

    private static async Task<JsonElement> UploadAsync(TestTablet tablet, params JsonObject[] commands) =>
        await ReadAsync(await tablet.SendAsync(HttpMethod.Post, "/api/v1/sync/batches", new { commands }), HttpStatusCode.OK);

    private async Task<IReadOnlyList<JsonElement>> WorkOrdersAsync(Company company) =>
        [.. (await ReadAsync(await host.SendAsync(HttpMethod.Get, "/api/v1/maintenance/work-orders", host.Admin(company)), HttpStatusCode.OK)).GetProperty("items").EnumerateArray()];

    [Fact]
    public async Task A_breakdown_signed_on_the_tablet_becomes_a_corrective_work_order_to_approve_and_sending_it_again_changes_nothing()
    {
        var company = await host.CompanyAsync("mnt");
        using var tablet = await host.TabletAsync(company);
        host.Clock.Advance(TimeSpan.FromMinutes(30));
        var record = Breakdown(company.Excavator, host.Clock.GetUtcNow().AddMinutes(-2));
        var command = Command(tablet, 1, Type, Signed(tablet, "maintenance.breakdown", "breakdownId", record, company.Operator));

        var upload = await UploadAsync(tablet, command);

        upload.GetProperty("results")[0].GetProperty("status").GetString().Should().Be("accepted", upload.ToString());
        var order = (await WorkOrdersAsync(company)).Should().ContainSingle().Subject;
        order.GetProperty("id").GetString().Should().Be(record["breakdownId"]!.GetValue<string>());
        order.GetProperty("type").GetString().Should().Be("corrective");
        order.GetProperty("status").GetString().Should().Be("requested");
        order.GetProperty("priority").GetString().Should().Be("high");
        order.GetProperty("machineStopped").GetBoolean().Should().BeTrue();
        order.GetProperty("photos").EnumerateArray().Select(p => p.GetString()).Should().Equal(Photo('e'));
        order.GetProperty("number").GetString().Should().StartWith("OT-");

        var again = await UploadAsync(tablet, command);
        again.GetProperty("results")[0].GetProperty("status").GetString().Should().Be("duplicate");
        (await WorkOrdersAsync(company)).Should().ContainSingle();
    }

    [Fact]
    public async Task A_breakdown_of_a_machine_that_runs_on_is_normal_priority_and_two_in_one_upload_take_two_numbers()
    {
        var company = await host.CompanyAsync("mnt2");
        using var tablet = await host.TabletAsync(company);
        host.Clock.Advance(TimeSpan.FromMinutes(30));
        var at = host.Clock.GetUtcNow().AddMinutes(-2);
        var (first, second) = (Breakdown(company.Excavator, at, stopped: false), Breakdown(company.Loader, at));

        var upload = await UploadAsync(
            tablet,
            Command(tablet, 1, Type, Signed(tablet, "maintenance.breakdown", "breakdownId", first, company.Operator)),
            Command(tablet, 2, Type, Signed(tablet, "maintenance.breakdown", "breakdownId", second, company.Operator)));

        upload.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("status").GetString()).Should().OnlyContain(s => s == "accepted", upload.ToString());
        var orders = await WorkOrdersAsync(company);
        orders.Select(o => o.GetProperty("number").GetString()).Distinct().Should().HaveCount(2);
        orders.Single(o => o.GetProperty("id").GetString() == first["breakdownId"]!.GetValue<string>()).GetProperty("priority").GetString().Should().Be("normal");
    }

    [Fact]
    public async Task A_machine_of_no_company_is_refused_and_another_company_never_sees_the_work_order()
    {
        var company = await host.CompanyAsync("mnt3");
        using var tablet = await host.TabletAsync(company);
        host.Clock.Advance(TimeSpan.FromMinutes(30));
        var at = host.Clock.GetUtcNow().AddMinutes(-2);

        var unknown = await UploadAsync(tablet, Command(tablet, 1, Type, Signed(tablet, "maintenance.breakdown", "breakdownId", Breakdown(Guid.NewGuid(), at), company.Operator)));
        var good = await UploadAsync(tablet, Command(tablet, 2, Type, Signed(tablet, "maintenance.breakdown", "breakdownId", Breakdown(company.Excavator, at), company.Operator)));

        unknown.GetProperty("results")[0].GetProperty("status").GetString().Should().Be("rejected");
        unknown.GetProperty("results")[0].GetProperty("code").GetString().Should().Be("maintenance.asset_unknown");
        good.GetProperty("results")[0].GetProperty("status").GetString().Should().Be("accepted");
        (await WorkOrdersAsync(await host.CompanyAsync("mnt4"))).Should().BeEmpty();
    }
}
