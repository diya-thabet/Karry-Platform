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
        var downtime = (await ReadAsync(await host.SendAsync(HttpMethod.Get, $"/api/v1/maintenance/assets/{company.Excavator}/downtime", host.Admin(company)), HttpStatusCode.OK))
            .GetProperty("items").EnumerateArray().Should().ContainSingle().Which;
        downtime.GetProperty("cause").GetString().Should().Be("mechanical");
        downtime.GetProperty("startedAt").GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.Parse(record["reportedAt"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture), TimeSpan.FromMilliseconds(1), "it starts when the operator saw it, not when it arrived");
        downtime.GetProperty("endedAt").ValueKind.Should().Be(JsonValueKind.Null);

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

    private const string ReportType = "maintenance.field_report.v1";

    private async Task<Guid> ScheduledAsync(Company company, string[] checklist)
    {
        host.Clock.Advance(TimeSpan.FromMinutes(30));
        var admin = host.Admin(company);
        var made = await ReadAsync(await host.SendAsync(HttpMethod.Post, "/api/v1/maintenance/work-orders", admin,
            new { assetId = company.Excavator, type = "corrective", priority = "normal", description = "Fuite", downtimeRequired = false, tasks = checklist }), HttpStatusCode.Created);
        var id = made.GetProperty("id").GetGuid();
        await ReadAsync(await host.SendAsync(HttpMethod.Post, $"/api/v1/maintenance/work-orders/{id}/actions", admin, new { action = "approve" }), HttpStatusCode.OK);
        var start = host.Clock.GetUtcNow().AddDays(1);
        await ReadAsync(await host.SendAsync(HttpMethod.Post, $"/api/v1/maintenance/work-orders/{id}/actions", admin,
            new { action = "schedule", plan = new { start, end = start.AddHours(4), mechanics = new[] { company.AdminSubject } } }), HttpStatusCode.OK);
        return id;
    }

    private async Task<JsonElement> OrderAsync(Company company, Guid id) =>
        await ReadAsync(await host.SendAsync(HttpMethod.Get, $"/api/v1/maintenance/work-orders/{id}", host.Admin(company)), HttpStatusCode.OK);

    private static JsonObject Report(Guid workOrder, DateTimeOffset at, bool complete, int[] done) => new()
    {
        ["reportId"] = Guid.CreateVersion7().ToString(),
        ["workOrderId"] = workOrder.ToString(),
        ["at"] = Instant(at),
        ["doneTasks"] = new JsonArray([.. done.Select(d => (JsonNode)JsonValue.Create(d)!)]),
        ["labour"] = new JsonArray(new JsonObject { ["start"] = Instant(at.AddHours(-2)), ["end"] = Instant(at) }),
        ["parts"] = new JsonArray(new JsonObject { ["name"] = "Flexible hydraulique", ["quantity"] = 1 }),
        ["meters"] = new JsonArray(),
        ["photos"] = new JsonArray(new JsonObject { ["kind"] = "after", ["photo"] = Photo('f') }),
        ["complete"] = complete,
    };

    [Fact]
    public async Task A_mechanics_signed_report_starts_the_work_adds_its_hours_and_parts_and_a_signed_completion_completes_it()
    {
        var company = await host.CompanyAsync("mntrep");
        using var tablet = await host.TabletAsync(company);
        var id = await ScheduledAsync(company, ["Remplacer le flexible", "Tester le circuit"]);
        var record = Report(id, host.Clock.GetUtcNow().AddMinutes(-2), complete: true, done: [0, 1]);

        var command = Command(tablet, 1, ReportType, Signed(tablet, "maintenance.field_report", "reportId", record, company.Operator));

        var upload = await UploadAsync(tablet, command);

        var result = upload.GetProperty("results")[0];
        result.GetProperty("status").GetString().Should().Be("conflict", upload.ToString());
        result.GetProperty("flags").EnumerateArray().Select(f => f.GetString()).Should().Equal("not_planned");
        var order = await OrderAsync(company, id);
        order.GetProperty("status").GetString().Should().Be("completed");
        order.GetProperty("tasks").EnumerateArray().Select(t => t.GetProperty("done").GetBoolean()).Should().OnlyContain(done => done);
        order.GetProperty("labour")[0].GetProperty("hours").GetDecimal().Should().Be(2m);
        order.GetProperty("parts")[0].GetProperty("name").GetString().Should().Be("Flexible hydraulique");

        var again = await UploadAsync(tablet, command);
        again.GetProperty("results")[0].GetProperty("status").GetString().Should().Be("duplicate");
    }

    [Fact]
    public async Task A_report_with_open_lines_is_kept_and_leaves_the_work_in_progress_and_a_report_on_finished_work_changes_nothing()
    {
        var company = await host.CompanyAsync("mntrep2");
        using var tablet = await host.TabletAsync(company);
        var open = await ScheduledAsync(company, ["Un", "Deux"]);
        var closed = await ScheduledAsync(company, []);
        await ReadAsync(await host.SendAsync(HttpMethod.Post, $"/api/v1/maintenance/work-orders/{closed}/actions", host.Admin(company), new { action = "start" }), HttpStatusCode.OK);
        await ReadAsync(await host.SendAsync(HttpMethod.Post, $"/api/v1/maintenance/work-orders/{closed}/actions", host.Admin(company), new { action = "complete" }), HttpStatusCode.OK);
        var at = host.Clock.GetUtcNow().AddMinutes(-2);

        var upload = await UploadAsync(
            tablet,
            Command(tablet, 1, ReportType, Signed(tablet, "maintenance.field_report", "reportId", Report(open, at, complete: true, done: [0]), company.Operator)),
            Command(tablet, 2, ReportType, Signed(tablet, "maintenance.field_report", "reportId", Report(closed, at, complete: false, done: []), company.Operator)));

        var flags = upload.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("flags").EnumerateArray().Select(f => f.GetString()).ToList()).ToList();
        flags[0].Should().Contain("tasks_open");
        flags[1].Should().Contain("work_order_not_open");
        (await OrderAsync(company, open)).GetProperty("status").GetString().Should().Be("in_progress");
        (await OrderAsync(company, closed)).GetProperty("labour").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task A_report_on_a_work_order_of_no_company_is_refused()
    {
        var company = await host.CompanyAsync("mntrep3");
        using var tablet = await host.TabletAsync(company);
        host.Clock.Advance(TimeSpan.FromMinutes(30));

        var upload = await UploadAsync(tablet, Command(tablet, 1, ReportType, Signed(tablet, "maintenance.field_report", "reportId", Report(Guid.NewGuid(), host.Clock.GetUtcNow().AddMinutes(-2), complete: false, done: []), company.Operator)));

        upload.GetProperty("results")[0].GetProperty("code").GetString().Should().Be("maintenance.workorder_not_found");
    }
}
