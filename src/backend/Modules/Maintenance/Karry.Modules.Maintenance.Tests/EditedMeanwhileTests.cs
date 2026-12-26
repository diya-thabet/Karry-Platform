using System.Net;
using System.Text.Json;
using Karry.Testing;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>A form saved after someone else's change is refused, and their change stays (H-C1; US-P4-MNT-07, US-P4-MNT-08, US-P4-MNT-10).</summary>
[Trait("Story", "US-P4-MNT-08")]
public sealed class EditedMeanwhileTests(MaintenanceHost host) : IClassFixture<MaintenanceHost>
{
    private static readonly object Costs = new { currency = "EUR", labourRate = 40m, partsCost = 10m, externalCost = 0m };

    private static object Hours(decimal hours) => new
    {
        doneTasks = Array.Empty<int>(),
        labour = new[] { new { mechanic = MaintenanceHost.Mechanic, hours } },
        parts = Array.Empty<object>(),
    };

    private static object Plan(params string[] tasks) => new
    {
        name = "Excavators",
        assetType = "excavator",
        tasks = tasks.Select(name => new { name, interval = new { days = 7 } }),
    };

    private static JsonElement Version(JsonElement record) => record.GetProperty("version");

    private static async Task RefusedAsync(HttpResponseMessage answer)
    {
        answer.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await WorkOrderCalls.Json(answer)).GetProperty("code").GetString().Should().Be("request.version_conflict");
    }

    /// <summary>Work under way, and the work order as a form opened now shows it.</summary>
    private async Task<(WorkOrderCalls Caller, string Path, JsonElement Shown)> UnderWayAsync()
    {
        var site = Guid.CreateVersion7();
        var caller = new WorkOrderCalls(host, TestTokens.ForTenant(await WorkOrderCalls.TenantAsync(host)));
        host.SiteOf[MaintenanceHost.Mechanic] = site;
        var order = await caller.OrderAsync(new Excavated(site));
        await caller.ActAsync(order, new { action = "approve" });
        await caller.ActAsync(order, new { action = "schedule", plan = new { start = "2026-12-20T08:00:00Z", end = "2026-12-20T12:00:00Z", mechanics = new[] { MaintenanceHost.Mechanic } } });
        var started = await caller.ActAsync(order, new { action = "start" });
        started.StatusCode.Should().Be(HttpStatusCode.OK);
        return (caller, $"work-orders/{order.Id}", await WorkOrderCalls.Json(started));
    }

    [Fact]
    public async Task Hours_reported_while_the_form_was_open_are_not_erased_by_it()
    {
        var (caller, path, shown) = await UnderWayAsync();
        var reported = await WorkOrderCalls.Json(await caller.SaveAsync($"{path}/report", Hours(3m), Version(shown)));

        await RefusedAsync(await caller.SaveAsync($"{path}/report", Hours(1m), Version(shown)));

        var kept = await WorkOrderCalls.Json(await caller.SaveAsync($"{path}/costs", Costs, Version(reported)));
        kept.GetProperty("labourHours").GetDecimal().Should().Be(3m);
    }

    [Fact]
    public async Task One_person_saves_the_report_the_costs_and_the_report_again_on_the_version_each_answer_gives()
    {
        var (caller, path, shown) = await UnderWayAsync();
        var first = await WorkOrderCalls.Json(await caller.SaveAsync($"{path}/report", Hours(2m), Version(shown)));
        var priced = await WorkOrderCalls.Json(await caller.SaveAsync($"{path}/costs", Costs, Version(first)));

        var last = await caller.SaveAsync($"{path}/report", Hours(4m), Version(priced));

        last.StatusCode.Should().Be(HttpStatusCode.OK);
        (await WorkOrderCalls.Json(last)).GetProperty("totalCost").GetDecimal().Should().Be(170m);
    }

    [Fact]
    public async Task Costs_typed_on_an_older_work_order_are_refused()
    {
        var (caller, path, shown) = await UnderWayAsync();
        await caller.SaveAsync($"{path}/costs", Costs, Version(shown));

        await RefusedAsync(await caller.SaveAsync($"{path}/costs", Costs, Version(shown)));
    }

    [Fact]
    public async Task A_task_added_to_a_plan_meanwhile_is_not_removed_by_an_older_form()
    {
        var caller = new WorkOrderCalls(host, TestTokens.ForTenant(await WorkOrderCalls.TenantAsync(host)));
        var opened = await caller.MakePlanAsync(Plan("Greasing"));
        var path = $"plans/{opened.GetProperty("id").GetGuid()}";
        var theirs = await WorkOrderCalls.Json(await caller.SaveAsync(path, Plan("Greasing", "Filters"), Version(opened)));

        await RefusedAsync(await caller.SaveAsync(path, Plan("Greasing", "Belts"), Version(opened)));

        var mine = await caller.SaveAsync(path, Plan("Greasing", "Filters", "Belts"), Version(theirs));
        mine.StatusCode.Should().Be(HttpStatusCode.OK, "the form was opened again");
    }
}
