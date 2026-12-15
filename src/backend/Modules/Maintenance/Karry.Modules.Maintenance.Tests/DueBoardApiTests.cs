using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Testing;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>What is due on the machines, from the plans and the verified use (US-P4-MNT-07 AC2).</summary>
[Trait("Story", "US-P4-MNT-07")]
public sealed class DueBoardApiTests(MaintenanceHost host) : IClassFixture<MaintenanceHost>
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private static readonly string[] Oil = ["Oil"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Yard(string Admin, Guid Machine, Guid Plan, Guid Task);

    private async Task<Yard> YardAsync()
    {
        var slug = $"d-{Guid.NewGuid():N}"[..20];
        var created = await Send(TestTokens.ForPlatformOperator(), HttpMethod.Post, "/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" });
        var tenant = (await Json(created)).GetProperty("id").GetGuid();
        var admin = TestTokens.ForTenant(tenant);
        var machine = host.Registry.Excavator(new Excavated(Guid.CreateVersion7())).Machine;
        var plan = await Json(await Send(admin, HttpMethod.Post, Url("plans"), new
        {
            name = "EXC-1",
            assetId = machine,
            tasks = new[] { new { name = "250 h service", interval = new { use = 250, unit = "hours" }, checklist = Oil, kit = Array.Empty<object>() } },
        }));
        return new Yard(admin, machine, plan.GetProperty("id").GetGuid(), plan.GetProperty("tasks")[0].GetProperty("id").GetGuid());
    }

    private static string Url(string path) => $"/api/v1/maintenance/{path}";

    private Task<HttpResponseMessage> Since(Yard yard, int daysAgo) =>
        Send(yard.Admin, HttpMethod.Put, Url($"plans/{yard.Plan}/baselines"), new { taskId = yard.Task, assetId = yard.Machine, since = Today.AddDays(-daysAgo).ToString("yyyy-MM-dd") });

    private async Task<JsonElement> DueOf(Yard yard)
    {
        var due = await Json(await Send(yard.Admin, HttpMethod.Get, Url("plans/due")));
        return due.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("taskId").GetGuid() == yard.Task);
    }

    [Fact]
    public async Task A_new_task_starts_counting_today_and_is_ok_until_the_machine_works()
    {
        var yard = await YardAsync();

        var due = await DueOf(yard);

        due.GetProperty("state").GetString().Should().Be("ok");
        due.GetProperty("since").GetString().Should().Be(Today.ToString("yyyy-MM-dd"));
        due.GetProperty("useLeft").GetDecimal().Should().Be(250m);
        due.GetProperty("assetCode").GetString().Should().Be("EXC-1");
    }

    [Theory]
    [InlineData(100, "ok", 150)]
    [InlineData(230, "due_soon", 20)]
    [InlineData(260, "overdue", -10)]
    public async Task The_verified_use_since_the_last_done_day_decides_the_state(int hours, string state, int left)
    {
        var yard = await YardAsync();
        (await Since(yard, daysAgo: 40)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        host.Field.WorkedOn(yard.Machine, Today.AddDays(-30), hours);
        host.Field.WorkedOn(yard.Machine, Today.AddDays(-40), 999);

        var due = await DueOf(yard);

        due.GetProperty("state").GetString().Should().Be(state);
        due.GetProperty("useLeft").GetDecimal().Should().Be(left);
    }

    [Fact]
    public async Task The_planner_cannot_give_a_future_day_or_a_task_the_plan_does_not_have()
    {
        var yard = await YardAsync();

        var future = await Since(yard, daysAgo: -3);
        var other = await Send(yard.Admin, HttpMethod.Put, Url($"plans/{yard.Plan}/baselines"), new { taskId = Guid.CreateVersion7(), assetId = yard.Machine, since = Today.ToString("yyyy-MM-dd") });

        future.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        other.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(future)).GetProperty("code").GetString().Should().Be("maintenance.plan_baseline_invalid");
    }

    [Fact]
    public async Task The_window_is_the_companys_and_decides_what_is_due_soon()
    {
        var yard = await YardAsync();
        await Since(yard, daysAgo: 40);
        host.Field.WorkedOn(yard.Machine, Today.AddDays(-30), 230);

        var narrow = await Send(yard.Admin, HttpMethod.Put, Url("plans/window"), new { days = 0, sharePercent = 0 });
        var stateAfter = (await DueOf(yard)).GetProperty("state").GetString();
        var wrong = await Send(yard.Admin, HttpMethod.Put, Url("plans/window"), new { days = 7, sharePercent = 101 });
        var current = await Json(await Send(yard.Admin, HttpMethod.Get, Url("plans/window")));

        (await Json(narrow)).GetProperty("sharePercent").GetInt32().Should().Be(0);
        stateAfter.Should().Be("ok");
        wrong.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        current.GetProperty("days").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task A_machines_task_that_replaces_a_task_of_its_type_hides_it_on_that_machine()
    {
        var yard = await YardAsync();
        var type = await Json(await Send(yard.Admin, HttpMethod.Post, Url("plans"), new
        {
            name = "Excavators",
            assetType = "excavator",
            tasks = new[] { new { name = "Greasing", interval = new { days = 7 }, checklist = Array.Empty<string>(), kit = Array.Empty<object>() } },
        }));
        var greasing = type.GetProperty("tasks")[0].GetProperty("id").GetGuid();
        var before = (await Json(await Send(yard.Admin, HttpMethod.Get, Url("plans/due")))).GetProperty("items").EnumerateArray().Any(i => i.GetProperty("taskId").GetGuid() == greasing && i.GetProperty("assetId").GetGuid() == yard.Machine);

        await Send(yard.Admin, HttpMethod.Put, Url($"plans/{yard.Plan}"), new
        {
            name = "EXC-1",
            tasks = new[] { new { name = "Own greasing", interval = new { days = 3 }, checklist = Array.Empty<string>(), kit = Array.Empty<object>(), replaces = greasing } },
        });
        var after = (await Json(await Send(yard.Admin, HttpMethod.Get, Url("plans/due")))).GetProperty("items").EnumerateArray().Any(i => i.GetProperty("taskId").GetGuid() == greasing && i.GetProperty("assetId").GetGuid() == yard.Machine);

        before.Should().BeTrue();
        after.Should().BeFalse();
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
