using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Testing;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>Preventive plans over HTTP: who keeps which plan, and what a plan holds (US-P4-MNT-07).</summary>
[Trait("Story", "US-P4-MNT-07")]
public sealed class PlanApiTests(MaintenanceHost host) : IClassFixture<MaintenanceHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Uri Route(string path) => new($"/api/v1/maintenance/{path}", UriKind.Relative);

    private sealed record Yard(Guid Tenant, string Admin, Guid Machine, Guid Site);

    private static object Task(string name, object? interval = null, Guid? replaces = null, Guid? id = null) => new
    {
        id,
        name,
        interval = interval ?? new { use = 250, unit = "hours" },
        checklist = new[] { "Change the oil" },
        kit = new[] { new { name = "Filter", quantity = 2 } },
        estimatedMinutes = 90,
        replaces,
    };

    private async Task<Yard> YardAsync()
    {
        var slug = $"p-{Guid.NewGuid():N}"[..20];
        var created = await Send(TestTokens.ForPlatformOperator(), HttpMethod.Post, "/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" });
        var tenant = (await Json(created)).GetProperty("id").GetGuid();
        var site = Guid.CreateVersion7();
        return new Yard(tenant, TestTokens.ForTenant(tenant), host.Registry.Excavator(new Excavated(site)).Machine, site);
    }

    [Fact]
    public async Task A_plan_for_a_machine_type_is_made_read_and_listed_with_its_tasks()
    {
        var yard = await YardAsync();

        var made = await Send(yard.Admin, HttpMethod.Post, Route("plans"), new { name = "Excavators", assetType = "excavator", tasks = new[] { Task("250 h service") } });
        var plan = await Json(made);
        var listed = await Json(await Send(yard.Admin, HttpMethod.Get, Route("plans")));

        made.StatusCode.Should().Be(HttpStatusCode.Created);
        plan.GetProperty("assetType").GetString().Should().Be("excavator");
        plan.GetProperty("siteId").ValueKind.Should().Be(JsonValueKind.Null);
        plan.GetProperty("tasks")[0].GetProperty("id").GetGuid().Should().NotBeEmpty();
        plan.GetProperty("tasks")[0].GetProperty("interval").GetProperty("unit").GetString().Should().Be("hours");
        listed.GetProperty("items").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()).Should().Contain(plan.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task A_plan_for_one_machine_keeps_its_site_and_an_unknown_machine_is_not_found()
    {
        var yard = await YardAsync();

        var made = await Json(await Send(yard.Admin, HttpMethod.Post, Route("plans"), new { name = "EXC-1", assetId = yard.Machine, tasks = new[] { Task("Greasing", new { days = 7 }) } }));
        var unknown = await Send(yard.Admin, HttpMethod.Post, Route("plans"), new { name = "x", assetId = Guid.CreateVersion7(), tasks = new[] { Task("Greasing", new { days = 7 }) } });

        made.GetProperty("siteId").GetGuid().Should().Be(yard.Site);
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_plan_must_be_for_a_type_or_a_machine_and_valid()
    {
        var yard = await YardAsync();
        var both = new { name = "x", assetType = "excavator", assetId = yard.Machine, tasks = new[] { Task("A") } };
        var noInterval = new { name = "x", assetType = "excavator", tasks = new[] { Task("A", new { }) } };
        var repeated = new { name = "x", assetType = "excavator", tasks = new[] { Task("A"), Task("a") } };

        (await Code(await Send(yard.Admin, HttpMethod.Post, Route("plans"), both))).Should().Be("maintenance.plan_scope_invalid");
        (await Code(await Send(yard.Admin, HttpMethod.Post, Route("plans"), noInterval))).Should().Be("maintenance.plan_tasks_invalid");
        (await Code(await Send(yard.Admin, HttpMethod.Post, Route("plans"), repeated))).Should().Be("maintenance.plan_task_names_repeat");
    }

    [Fact]
    public async Task Revising_keeps_the_id_of_a_known_task_and_gives_a_new_one_to_the_rest_then_archiving_closes_the_plan()
    {
        var yard = await YardAsync();
        var plan = await Json(await Send(yard.Admin, HttpMethod.Post, Route("plans"), new { name = "Excavators", assetType = "excavator", tasks = new[] { Task("250 h service") } }));
        var id = plan.GetProperty("id").GetGuid();
        var kept = plan.GetProperty("tasks")[0].GetProperty("id").GetGuid();

        var revised = await Json(await Send(yard.Admin, HttpMethod.Put, Route($"plans/{id}"), new { name = "Excavators 2027", tasks = new[] { Task("250 h service", id: kept), Task("500 h service", id: Guid.CreateVersion7()) } }));
        var archived = await Send(yard.Admin, HttpMethod.Post, Route($"plans/{id}/archive"));
        var again = await Send(yard.Admin, HttpMethod.Put, Route($"plans/{id}"), new { name = "Late", tasks = new[] { Task("A") } });
        var listed = await Json(await Send(yard.Admin, HttpMethod.Get, Route("plans")));

        revised.GetProperty("tasks")[0].GetProperty("id").GetGuid().Should().Be(kept);
        revised.GetProperty("tasks")[1].GetProperty("name").GetString().Should().Be("500 h service");
        archived.StatusCode.Should().Be(HttpStatusCode.OK);
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        listed.GetProperty("items").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()).Should().NotContain(id);
    }

    [Fact]
    public async Task A_machines_task_may_replace_a_task_of_its_types_plan_and_nothing_else_may_replace_one()
    {
        var yard = await YardAsync();
        var type = await Json(await Send(yard.Admin, HttpMethod.Post, Route("plans"), new { name = "Excavators", assetType = "excavator", tasks = new[] { Task("250 h service") } }));
        var typeTask = type.GetProperty("tasks")[0].GetProperty("id").GetGuid();

        var replacing = await Send(yard.Admin, HttpMethod.Post, Route("plans"), new { name = "EXC-1", assetId = yard.Machine, tasks = new[] { Task("300 h service", replaces: typeTask) } });
        var unknown = await Send(yard.Admin, HttpMethod.Post, Route("plans"), new { name = "EXC-1 b", assetId = yard.Machine, tasks = new[] { Task("x", replaces: Guid.CreateVersion7()) } });
        var fromType = await Send(yard.Admin, HttpMethod.Post, Route("plans"), new { name = "Types", assetType = "loader", tasks = new[] { Task("x", replaces: typeTask) } });

        replacing.StatusCode.Should().Be(HttpStatusCode.Created);
        (await Code(unknown)).Should().Be("maintenance.plan_replaces_invalid");
        (await Code(fromType)).Should().Be("maintenance.plan_replaces_invalid");
    }

    [Fact]
    public async Task Plans_are_kept_by_those_who_manage_the_site_and_types_only_by_those_who_manage_the_company()
    {
        var yard = await YardAsync();
        host.SiteOf[MaintenanceHost.SiteManager] = yard.Site;
        host.SiteOf[MaintenanceHost.Mechanic] = yard.Site;
        var manager = TestTokens.ForTenant(yard.Tenant, subject: MaintenanceHost.SiteManager);
        var mechanic = TestTokens.ForTenant(yard.Tenant, subject: MaintenanceHost.Mechanic);
        var body = new { name = "EXC-1", assetId = yard.Machine, tasks = new[] { Task("Greasing", new { days = 7 }) } };

        var byManager = await Send(manager, HttpMethod.Post, Route("plans"), body);
        var typeByManager = await Send(manager, HttpMethod.Post, Route("plans"), new { name = "Types", assetType = "excavator", tasks = new[] { Task("A") } });
        var byMechanic = await Send(mechanic, HttpMethod.Post, Route("plans"), body);
        var seenByMechanic = await Send(mechanic, HttpMethod.Get, Route("plans"));
        host.SiteOf[MaintenanceHost.SiteManager] = Guid.CreateVersion7();
        var elsewhere = await Send(manager, HttpMethod.Post, Route("plans"), body);

        byManager.StatusCode.Should().Be(HttpStatusCode.Created);
        typeByManager.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        byMechanic.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        seenByMechanic.StatusCode.Should().Be(HttpStatusCode.OK);
        elsewhere.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private static async Task<string?> Code(HttpResponseMessage response) => (await Json(response)).GetProperty("code").GetString();

    private Task<HttpResponseMessage> Send(string token, HttpMethod method, Uri path, object? body = null) => Send(token, method, path.ToString(), body);

    private async Task<HttpResponseMessage> Send(string token, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        if (method != HttpMethod.Get)
        {
            request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
}
