using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Outbox;
using Karry.Modules.Maintenance.Infrastructure;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>Work orders over HTTP: who may do each step, and what each step needs (US-P4-MNT-08).</summary>
[Trait("Story", "US-P4-MNT-08")]
public sealed class WorkOrderApiTests(MaintenanceHost host) : IClassFixture<MaintenanceHost>
{
    private static readonly string[] Others = ["someone-else"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Uri Route(string path) => new($"/api/v1/maintenance/{path}", UriKind.Relative);

    /// <summary>A company with a machine on a site; its administrator's token.</summary>
    private sealed record Yard(Guid Tenant, Person Admin, Guid Machine, Guid Site);

    /// <summary>Someone signed in.</summary>
    private sealed record Person(string Token);

    /// <summary>What a step carries beyond its name.</summary>
    private sealed record Step(string? Reason = null, object? Plan = null);

    /// <summary>A request to the API.</summary>
    private sealed record Call(HttpMethod Method, Uri Path, object? Body = null)
    {
        public static Call Get(string path) => new(HttpMethod.Get, Route(path));

        public static Call Post(string path, object body) => new(HttpMethod.Post, Route(path), body);

        public static Call Put(string path, object body) => new(HttpMethod.Put, Route(path), body);
    }

    [Fact]
    public async Task A_work_order_goes_from_the_request_to_its_closing_by_the_hands_that_may_take_each_step()
    {
        var yard = await YardAsync();
        var mechanic = new Person(TestTokens.ForTenant(yard.Tenant, subject: MaintenanceHost.Mechanic));
        host.SiteOf[MaintenanceHost.Mechanic] = yard.Site;
        var id = await RequestAsync(yard, mechanic, tasks: ["Replace the hose", "Test the circuit"]);

        (await Act(yard.Admin, id, "approve")).StatusCode.Should().Be(HttpStatusCode.OK);
        var plan = new { start = "2026-12-20T08:00:00Z", end = "2026-12-20T12:00:00Z", mechanics = new[] { MaintenanceHost.Mechanic } };
        (await Act(mechanic, id, "schedule", new Step(Plan: plan))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Act(yard.Admin, id, "schedule", new Step(Plan: plan))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await Act(mechanic, id, "start")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Act(mechanic, id, "complete")).StatusCode.Should().Be(HttpStatusCode.Conflict, "two tasks are open");
        var report = new { doneTasks = new[] { 0, 1 }, labour = new[] { new { mechanic = MaintenanceHost.Mechanic, hours = 3.5m } }, parts = new[] { new { name = "Hose", quantity = 1 } } };
        (await Send(mechanic, Call.Put($"work-orders/{id}/report", report))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Act(mechanic, id, "complete")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Act(mechanic, id, "verify")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "a mechanic does not verify");
        (await Act(yard.Admin, id, "verify")).StatusCode.Should().Be(HttpStatusCode.OK);
        var closed = await Json(await Act(yard.Admin, id, "close"));

        closed.GetProperty("status").GetString().Should().Be("closed");
        closed.GetProperty("labour")[0].GetProperty("hours").GetDecimal().Should().Be(3.5m);
        closed.GetProperty("tasks").EnumerateArray().Should().OnlyContain(t => t.GetProperty("done").GetBoolean());
    }

    [Fact]
    public async Task A_mechanic_works_only_on_what_is_planned_for_them()
    {
        var yard = await YardAsync();
        var mechanic = new Person(TestTokens.ForTenant(yard.Tenant, subject: MaintenanceHost.Mechanic));
        host.SiteOf[MaintenanceHost.Mechanic] = yard.Site;
        var id = await RequestAsync(yard, yard.Admin);
        await Act(yard.Admin, id, "approve");
        await Act(yard.Admin, id, "schedule", new Step(Plan: new { start = "2026-12-20T08:00:00Z", end = "2026-12-20T12:00:00Z", mechanics = Others }));

        (await Act(mechanic, id, "start")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Act(yard.Admin, id, "start")).StatusCode.Should().Be(HttpStatusCode.OK, "one who manages the site may");
    }

    [Fact]
    public async Task The_backlog_counts_the_work_not_yet_done_on_the_site_asked()
    {
        var yard = await YardAsync();
        await RequestAsync(yard, yard.Admin);
        var cancelled = await RequestAsync(yard, yard.Admin);
        (await Act(yard.Admin, cancelled, "cancel", new Step(Reason: "Asked twice"))).StatusCode.Should().Be(HttpStatusCode.OK);

        var here = await Json(await Send(yard.Admin, Call.Get($"work-orders/backlog?siteId={yard.Site}")));
        var elsewhere = await Json(await Send(yard.Admin, Call.Get($"work-orders/backlog?siteId={Guid.CreateVersion7()}")));

        here.GetProperty("week").GetInt32().Should().Be(1);
        elsewhere.GetProperty("week").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Numbers_follow_each_other_without_a_gap_even_when_two_are_asked_at_once()
    {
        var yard = await YardAsync();

        var ids = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => RequestAsync(yard, yard.Admin)));

        var numbers = new List<string>();
        foreach (var id in ids)
        {
            numbers.Add((await Json(await Send(yard.Admin, Call.Get($"work-orders/{id}")))).GetProperty("number").GetString()!);
        }

        var year = DateTime.UtcNow.Year;
        numbers.Order().Should().Equal($"OT-{year}-0001", $"OT-{year}-0002", $"OT-{year}-0003");
    }

    [Fact]
    public async Task What_is_asked_wrongly_or_in_the_wrong_state_is_refused_with_its_reason()
    {
        var yard = await YardAsync();
        var id = await RequestAsync(yard, yard.Admin);

        (await Act(yard.Admin, id, "cancel")).StatusCode.Should().Be(HttpStatusCode.BadRequest, "a cancellation says why");
        (await Act(yard.Admin, id, "start")).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Act(yard.Admin, id, "hurry")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Send(yard.Admin, Call.Post("work-orders", new { assetId = yard.Machine, type = "other", description = "x" }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Send(yard.Admin, Call.Post("work-orders", new { assetId = Guid.CreateVersion7(), type = "corrective", description = "x" }))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Send(yard.Admin, Call.Post("work-orders", new { assetId = yard.Machine, type = "replacement", description = "x", replacesInstallationId = Guid.CreateVersion7() })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "the part is not fitted");
        (await Send(yard.Admin, Call.Get($"work-orders/{Guid.CreateVersion7()}"))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var cancelled = await Act(yard.Admin, id, "cancel", new Step("Not needed any more"));
        (await Json(cancelled)).GetProperty("status").GetString().Should().Be("cancelled");
        (await Act(yard.Admin, id, "approve")).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Another_site_sees_nothing_of_it_and_the_list_can_be_narrowed()
    {
        var yard = await YardAsync();
        var id = await RequestAsync(yard, yard.Admin);
        await Act(yard.Admin, id, "approve");
        var manager = new Person(TestTokens.ForTenant(yard.Tenant, subject: MaintenanceHost.SiteManager));
        host.SiteOf[MaintenanceHost.SiteManager] = Guid.CreateVersion7();

        (await Items(manager, "")).Should().BeEmpty();
        (await Send(manager, Call.Get($"work-orders/{id}"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Act(manager, id, "close")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await Items(yard.Admin, "?status=approved")).Should().ContainSingle();
        (await Items(yard.Admin, "?status=in_progress")).Should().BeEmpty();
        (await Items(yard.Admin, $"?assetId={Guid.CreateVersion7()}")).Should().BeEmpty();
        (await Send(yard.Admin, Call.Get("work-orders?status=nonsense"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    [Trait("Story", "US-P4-MNT-10")]
    public async Task Costs_are_entered_by_those_who_may_and_seen_only_by_those_who_may_see_them()
    {
        var yard = await YardAsync();
        var manager = new Person(TestTokens.ForTenant(yard.Tenant, subject: MaintenanceHost.SiteManager));
        var mechanic = new Person(TestTokens.ForTenant(yard.Tenant, subject: MaintenanceHost.Mechanic));
        host.SiteOf[MaintenanceHost.SiteManager] = yard.Site;
        host.SiteOf[MaintenanceHost.Mechanic] = yard.Site;
        var id = await RequestAsync(yard, yard.Admin);
        await Act(yard.Admin, id, "approve");
        await Act(yard.Admin, id, "schedule", new Step(Plan: new { start = "2026-12-20T08:00:00Z", end = "2026-12-20T12:00:00Z", mechanics = Others }));
        await Act(yard.Admin, id, "start");
        await Send(yard.Admin, Call.Put($"work-orders/{id}/report", new { doneTasks = Array.Empty<int>(), labour = new[] { new { mechanic = "m-1", hours = 2m } }, parts = Array.Empty<object>() }));
        var costs = new { currency = "tnd", labourRate = 20m, partsCost = 100m, externalCost = 10m };

        (await Send(manager, Call.Put($"work-orders/{id}/costs", costs))).StatusCode.Should().Be(HttpStatusCode.Forbidden, "a site manager reads costs, not enters them");
        (await Send(mechanic, Call.Put($"work-orders/{id}/costs", costs))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var entered = await Json(await Send(yard.Admin, Call.Put($"work-orders/{id}/costs", costs)));
        entered.GetProperty("totalCost").GetDecimal().Should().Be(150m);
        entered.GetProperty("costCurrency").GetString().Should().Be("TND");
        entered.GetProperty("priceable").GetBoolean().Should().BeTrue();

        var seen = await Json(await Send(manager, Call.Get($"work-orders/{id}")));
        seen.GetProperty("totalCost").GetDecimal().Should().Be(150m);
        seen.GetProperty("priceable").GetBoolean().Should().BeFalse();
        var hidden = await Json(await Send(mechanic, Call.Get($"work-orders/{id}")));
        foreach (var field in new[] { "totalCost", "labourCost", "labourRate", "partsCost", "externalCost", "costCurrency" })
        {
            hidden.TryGetProperty(field, out var value).Should().BeFalse($"{field} is masked, not zero");
            value.ValueKind.Should().Be(JsonValueKind.Undefined);
        }

        (await Send(yard.Admin, Call.Put($"work-orders/{id}/costs", new { currency = "TND", partsCost = -1m }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_mechanics_hear_of_scheduled_work_and_the_verifiers_of_finished_work_once_each()
    {
        var yard = await YardAsync();
        var id = await RequestAsync(yard, yard.Admin);
        await Act(yard.Admin, id, "approve");
        await Act(yard.Admin, id, "schedule", new Step(Plan: new { start = "2026-12-20T08:00:00Z", end = "2026-12-20T12:00:00Z", mechanics = Others }));
        await Act(yard.Admin, id, "start");
        await Act(yard.Admin, id, "complete");

        await host.Services.GetRequiredService<OutboxDispatcher<MaintenanceDbContext>>().DispatchPendingAsync(int.MaxValue, Ct);

        var told = host.Notices.Published.Where(n => n.Parameters.GetValueOrDefault("workOrderId") == id.ToString("D")).ToList();
        told.Select(n => n.Type).Order().Should().Equal("maintenance.work_scheduled", "maintenance.work_to_verify");
        told.Single(n => n.Type == "maintenance.work_scheduled").Person.Should().Be(FakeAudiences.UserOf("someone-else"));
        told.Single(n => n.Type == "maintenance.work_to_verify").Person.Should().BeNull();
        told.Should().OnlyContain(n => n.Parameters["assetCode"] != "" && n.Parameters["number"].StartsWith("OT-", StringComparison.Ordinal) && n.Link == "/maintenance/work-orders");
    }

    [Fact]
    public async Task Scheduled_work_is_told_to_each_planned_person_by_name_and_to_no_one_who_is_not_a_user()
    {
        var yard = await YardAsync();
        host.SiteOf[MaintenanceHost.Mechanic] = yard.Site;
        var id = await RequestAsync(yard, yard.Admin);
        await Act(yard.Admin, id, "approve");
        (await Act(yard.Admin, id, "schedule", new Step(Plan: new { start = "2026-12-20T08:00:00Z", end = "2026-12-20T12:00:00Z", mechanics = new[] { MaintenanceHost.Mechanic, "someone-else", FakeAudiences.Ghost } }))).StatusCode.Should().Be(HttpStatusCode.OK);

        await host.Services.GetRequiredService<OutboxDispatcher<MaintenanceDbContext>>().DispatchPendingAsync(int.MaxValue, Ct);

        host.Notices.Published.Where(n => n.Type == "maintenance.work_scheduled" && n.Parameters["workOrderId"] == id.ToString("D")).Select(n => n.Person)
            .Should().BeEquivalentTo([FakeAudiences.UserOf(MaintenanceHost.Mechanic), FakeAudiences.UserOf("someone-else")]);
    }

    [Fact]
    public async Task Work_is_offered_to_those_who_may_do_work_on_its_site_and_planned_for_no_one_else()
    {
        var yard = await YardAsync();
        var id = await RequestAsync(yard, yard.Admin);
        host.SiteOf[MaintenanceHost.Mechanic] = Guid.NewGuid();
        await Act(yard.Admin, id, "approve");

        var view = await Json(await Send(yard.Admin, Call.Get($"work-orders/{id}/mechanics")));
        var refused = await Act(yard.Admin, id, "schedule", new Step(Plan: new { start = "2026-12-20T08:00:00Z", end = "2026-12-20T12:00:00Z", mechanics = new[] { MaintenanceHost.Mechanic } }));

        view.GetProperty("candidates").EnumerateArray().Select(p => p.GetProperty("name").GetString()).Should().Equal("Abdel Planner", "Someone Else");
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(refused)).GetProperty("code").GetString().Should().Be("maintenance.workorder_mechanic_not_allowed");
    }

    [Fact]
    public async Task The_first_version_of_the_picker_stays_for_those_who_plan_work()
    {
        var yard = await YardAsync();

        var people = await Json(await Send(yard.Admin, Call.Get("work-orders/people")));

        people.GetProperty("items").EnumerateArray().Should().HaveCount(3);
    }

    private async Task<Yard> YardAsync()
    {
        var slug = $"w-{Guid.NewGuid():N}"[..20];
        var created = await Send(new Person(TestTokens.ForPlatformOperator()), new Call(HttpMethod.Post, new Uri("/api/v1/tenancy/tenants", UriKind.Relative), new { slug, name = $"Carrière {slug}" }));
        var tenant = (await Json(created)).GetProperty("id").GetGuid();
        var site = Guid.CreateVersion7();
        return new Yard(tenant, new Person(TestTokens.ForTenant(tenant)), host.Registry.Excavator(new Excavated(site)).Machine, site);
    }

    private async Task<Guid> RequestAsync(Yard yard, Person who, string[]? tasks = null)
    {
        var made = await Send(who, Call.Post("work-orders", new
        {
            assetId = yard.Machine,
            type = "corrective",
            priority = "high",
            description = "Hydraulic leak",
            downtimeRequired = true,
            tasks = tasks ?? [],
        }));
        made.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(made)).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> Act(Person who, Guid id, string action, Step? more = null) =>
        Send(who, Call.Post($"work-orders/{id}/actions", new { action, reason = more?.Reason, plan = more?.Plan }));

    private async Task<IReadOnlyList<JsonElement>> Items(Person who, string query)
    {
        var listed = await Send(who, Call.Get($"work-orders{query}"));
        listed.StatusCode.Should().Be(HttpStatusCode.OK);
        return [.. (await Json(listed)).GetProperty("items").EnumerateArray()];
    }

    private async Task<HttpResponseMessage> Send(Person who, Call call)
    {
        using var request = new HttpRequestMessage(call.Method, call.Path) { Content = call.Body is null ? null : JsonContent.Create(call.Body) };
        if (call.Method != HttpMethod.Get)
        {
            request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", who.Token);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
}
