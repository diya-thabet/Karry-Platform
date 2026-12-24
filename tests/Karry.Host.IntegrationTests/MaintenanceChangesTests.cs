using System.Net;
using System.Text.Json;
using Karry.Testing;
using static Karry.Host.IntegrationTests.FuelPayloads;

namespace Karry.Host.IntegrationTests;

/// <summary>
/// P4.7 (US-P4-MNT-09 AC1): the scheduled and in-progress work orders of the tablet's site go down with the reference
/// data, so a mechanic sees them with no network; a completed one leaves; another site's and another company's never come.
/// </summary>
[Trait("Story", "US-P4-MNT-09")]
public sealed class MaintenanceChangesTests(SyncHost host) : IClassFixture<SyncHost>
{
    private const string Changes = "/api/v1/sync/changes";

    private static readonly string[] Checklist = ["Replace the hose", "Test the circuit"];

    private static readonly string[] CostFields = ["totalCost", "labourCost", "labourRate", "partsCost", "externalCost", "costs"];

    private async Task<Guid> ScheduledAsync(Company company, Guid asset, string description, string[]? tasks = null)
    {
        host.Clock.Advance(TimeSpan.FromMinutes(30));
        var admin = host.Admin(company);
        var made = await ReadAsync(await host.SendAsync(HttpMethod.Post, "/api/v1/maintenance/work-orders", admin,
            new { assetId = asset, type = "corrective", priority = "normal", description, downtimeRequired = false, tasks = tasks ?? Checklist }), HttpStatusCode.Created);
        var id = made.GetProperty("id").GetGuid();
        await ActAsync(admin, id, new { action = "approve" });
        var start = host.Clock.GetUtcNow().AddDays(1);
        await ActAsync(admin, id, new { action = "schedule", plan = new { start, end = start.AddHours(4), mechanics = new[] { company.AdminSubject } } });
        return id;
    }

    private async Task ActAsync(string admin, Guid id, object body) =>
        await ReadAsync(await host.SendAsync(HttpMethod.Post, $"/api/v1/maintenance/work-orders/{id}/actions", admin, body), HttpStatusCode.OK);

    private static async Task<JsonElement> PullAsync(TestTablet tablet, string? cursor = null)
    {
        var response = await tablet.SendAsync(HttpMethod.Get, cursor is null ? Changes : $"{Changes}?cursor={Uri.EscapeDataString(cursor)}");
        return await ReadAsync(response, HttpStatusCode.OK);
    }

    private static JsonElement Collection(JsonElement set) => set.GetProperty("changes").GetProperty("workOrders");

    [Fact]
    public async Task A_scheduled_work_order_of_the_site_comes_down_with_its_checklist_and_no_cost()
    {
        var company = await host.CompanyAsync("mntchg");
        using var tablet = await host.TabletAsync(company);
        var id = await ScheduledAsync(company, company.Excavator, "Fuite hydraulique");

        var rows = Collection(await PullAsync(tablet)).GetProperty("upserts").EnumerateArray().ToList();

        var row = rows.Should().ContainSingle(r => r.GetProperty("id").GetGuid() == id).Subject;
        row.GetProperty("status").GetString().Should().Be("scheduled");
        row.GetProperty("assetCode").GetString().Should().NotBeNullOrEmpty();
        row.GetProperty("tasks").EnumerateArray().Select(t => t.GetProperty("title").GetString()).Should().Equal(Checklist);
        row.GetProperty("plannedFor").GetArrayLength().Should().BeGreaterThan(0);
        foreach (var field in CostFields)
        {
            row.TryGetProperty(field, out _).Should().BeFalse($"{field} never goes to a tablet");
        }
    }

    [Fact]
    public async Task A_work_order_that_is_completed_leaves_the_tablet_and_one_of_another_site_never_comes()
    {
        var company = await host.CompanyAsync("mntchg2");
        using var tablet = await host.TabletAsync(company);
        var here = await ScheduledAsync(company, company.Excavator, "Ici", tasks: []);
        var elsewhere = await ScheduledAsync(company, company.Truck, "Ailleurs");
        await host.SendAsync(HttpMethod.Post, $"/api/v1/assets/{company.Truck}/move", host.Admin(company), new { siteId = company.South });
        var first = await PullAsync(tablet);
        var cursor = first.GetProperty("cursor").GetString()!;
        Collection(first).GetProperty("upserts").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).Should().Contain(here);
        host.Clock.Advance(TimeSpan.FromMinutes(1));

        await ActAsync(host.Admin(company), here, new { action = "start" });
        await ActAsync(host.Admin(company), here, new { action = "complete" });
        var delta = Collection(await PullAsync(tablet, cursor));

        delta.GetProperty("removes").EnumerateArray().Select(r => r.GetGuid()).Should().Contain(here);
        delta.GetProperty("upserts").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).Should().NotContain([here, elsewhere]);
    }

    [Fact]
    [Trait("Story", "US-P5-INV-05")]
    public async Task A_store_tablet_gets_the_orders_that_take_parts_until_they_are_verified()
    {
        var company = await host.CompanyAsync("mntchg5");
        using var store = await host.TabletAsync(company, role: "store");
        using var field = await host.TabletAsync(company);
        var id = await ScheduledAsync(company, company.Excavator, "Pompe", tasks: []);
        await ActAsync(host.Admin(company), id, new { action = "start" });
        await ActAsync(host.Admin(company), id, new { action = "complete" });

        var pulled = await PullAsync(store);
        var completed = Collection(pulled).GetProperty("upserts").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).ToList();
        var mechanic = await PullAsync(field);
        await ActAsync(host.Admin(company), id, new { action = "verify" });
        var delta = Collection(await PullAsync(store, pulled.GetProperty("cursor").GetString()));

        completed.Should().Contain(id, "parts are still booked to work that is done and not verified");
        delta.GetProperty("removes").EnumerateArray().Select(r => r.GetGuid()).Should().Contain(id);
        pulled.GetProperty("changes").EnumerateObject().Select(c => c.Name).Should().Contain(["stores", "stockItems", "stock"]).And.NotContain("trucks");
        Collection(mechanic).GetProperty("upserts").GetArrayLength().Should().Be(0);
        mechanic.GetProperty("changes").TryGetProperty("stock", out _).Should().BeFalse("a field tablet gets no stock");
    }

    [Fact]
    public async Task Another_company_s_tablet_gets_none_of_it()
    {
        var company = await host.CompanyAsync("mntchg3");
        await ScheduledAsync(company, company.Excavator, "Chez nous");
        using var other = await host.TabletAsync(await host.CompanyAsync("mntchg4"));

        var rows = Collection(await PullAsync(other)).GetProperty("upserts").EnumerateArray();

        rows.Should().BeEmpty();
    }
}
