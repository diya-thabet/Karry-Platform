using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Outbox;
using Karry.Modules.Maintenance.Application;
using Karry.Modules.Maintenance.Infrastructure;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>The work orders the plans make every night (US-P4-MNT-07 AC3).</summary>
[Trait("Story", "US-P4-MNT-07")]
public sealed class PreventiveWorkApiTests(MaintenanceHost host) : IClassFixture<MaintenanceHost>
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private static readonly string[] Checklist = ["Change the oil", "Grease the boom"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Yard(string Admin, Guid Machine, Guid Plan, Guid Task);

    private static string Url(string path) => $"/api/v1/maintenance/{path}";

    /// <summary>A company whose excavator has a 250 h service in its plan, last done 40 days ago, and worked <paramref name="hours"/> since.</summary>
    private async Task<Yard> YardAsync(decimal hours)
    {
        var slug = $"g-{Guid.NewGuid():N}"[..20];
        var tenant = (await Json(await Send(TestTokens.ForPlatformOperator(), HttpMethod.Post, "/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" }))).GetProperty("id").GetGuid();
        var admin = TestTokens.ForTenant(tenant);
        var machine = host.Registry.Excavator(new Excavated(Guid.CreateVersion7())).Machine;
        var plan = await Json(await Send(admin, HttpMethod.Post, Url("plans"), new
        {
            name = "Excavators",
            assetType = "excavator",
            tasks = new[] { new { name = "250 h service", interval = new { use = 250, unit = "hours" }, checklist = Checklist, kit = new[] { new { name = "Oil filter", quantity = 2 } }, estimatedMinutes = 120 } },
        }));
        var yard = new Yard(admin, machine, plan.GetProperty("id").GetGuid(), plan.GetProperty("tasks")[0].GetProperty("id").GetGuid());
        await Send(admin, HttpMethod.Put, Url($"plans/{yard.Plan}/baselines"), new { taskId = yard.Task, assetId = machine, since = Today.AddDays(-40).ToString("yyyy-MM-dd") });
        host.Field.WorkedOn(machine, Today.AddDays(-30), hours);
        return yard;
    }

    private async Task<IReadOnlyList<JsonElement>> RoundsAsync(Yard yard) =>
        [.. (await Json(await Send(yard.Admin, HttpMethod.Get, Url("work-orders")))).GetProperty("items").EnumerateArray().Where(o => o.GetProperty("assetId").GetGuid() == yard.Machine)];

    private Task<AlertRun> RunAsync() => host.Services.GetRequiredService<RaisePreventiveWork>().RunAsync(Ct);

    [Fact]
    public async Task A_task_that_is_due_soon_gets_one_work_order_asked_by_the_platform_with_its_checklist()
    {
        var yard = await YardAsync(hours: 230);

        await RunAsync();
        var rounds = await RoundsAsync(yard);

        var round = rounds.Should().ContainSingle().Subject;
        round.GetProperty("type").GetString().Should().Be("preventive");
        round.GetProperty("status").GetString().Should().Be("requested");
        round.GetProperty("requestedBy").GetString().Should().Be("karry");
        round.GetProperty("description").GetString().Should().Contain("250 h service").And.Contain("Oil filter x2").And.Contain("120 min").And.NotContain("Kit:");
        round.GetProperty("tasks").EnumerateArray().Select(t => t.GetProperty("title").GetString()).Should().Equal(Checklist);
    }

    [Fact]
    public async Task Running_again_or_at_the_same_moment_makes_no_second_work_order()
    {
        var yard = await YardAsync(hours: 260);

        await Task.WhenAll(RunAsync(), RunAsync());
        await RunAsync();

        (await RoundsAsync(yard)).Should().ContainSingle();
        var due = (await Json(await Send(yard.Admin, HttpMethod.Get, Url("plans/due")))).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("taskId").GetGuid() == yard.Task && i.GetProperty("assetId").GetGuid() == yard.Machine);
        due.GetProperty("openWorkOrderId").ValueKind.Should().Be(JsonValueKind.String);
    }

    [Fact]
    public async Task A_task_that_is_not_due_soon_makes_nothing()
    {
        var yard = await YardAsync(hours: 100);

        await RunAsync();

        (await RoundsAsync(yard)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_cancelled_round_is_a_skip_and_does_not_come_back_the_next_night()
    {
        var yard = await YardAsync(hours: 260);
        await RunAsync();
        var id = (await RoundsAsync(yard)).Single().GetProperty("id").GetGuid();

        await Send(yard.Admin, HttpMethod.Post, Url($"work-orders/{id}/actions"), new { action = "cancel", reason = "Done by the supplier" });
        await RunAsync();

        var rounds = await RoundsAsync(yard);
        rounds.Should().ContainSingle().Which.GetProperty("status").GetString().Should().Be("cancelled");
    }

    [Fact]
    public async Task The_planners_hear_of_a_work_order_a_plan_made_once_and_not_of_one_a_person_asked_for()
    {
        var yard = await YardAsync(hours: 240);
        await Send(yard.Admin, HttpMethod.Post, Url("work-orders"), new { assetId = yard.Machine, type = "corrective", priority = "normal", description = "Leak", downtimeRequired = false, tasks = Array.Empty<string>() });

        await RunAsync();
        await host.Services.GetRequiredService<OutboxDispatcher<MaintenanceDbContext>>().DispatchPendingAsync(int.MaxValue, Ct);

        var made = (await RoundsAsync(yard)).Single(o => o.GetProperty("type").GetString() == "preventive").GetProperty("id").GetGuid().ToString("D");
        var told = host.Notices.Published.Where(n => n.Type == "maintenance.service_due" && n.Parameters.GetValueOrDefault("workOrderId") == made).ToList();
        told.Should().ContainSingle().Which.Link.Should().Be("/maintenance/work-orders");
        host.Notices.Published.Where(n => n.Type == "maintenance.service_due").Should().NotContain(n => n.Parameters["assetCode"] == "" || n.Parameters["number"] == "");
    }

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
