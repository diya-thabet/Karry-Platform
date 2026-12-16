using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Maintenance.Application;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>US-P4-MNT-14: the stops proposed from what is due.</summary>
[Trait("Story", "US-P4-MNT-14")]
public sealed class GroupingApiTests(MaintenanceHost host) : IClassFixture<MaintenanceHost>
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Url(string path) => $"/api/v1/maintenance/{path}";

    [Fact]
    public async Task Two_tasks_due_close_together_are_one_stop_that_can_be_accepted_once()
    {
        var slug = $"g-{Guid.NewGuid():N}"[..20];
        var tenant = (await Json(await Send(TestTokens.ForPlatformOperator(), HttpMethod.Post, "/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" }))).GetProperty("id").GetGuid();
        var admin = TestTokens.ForTenant(tenant);
        var site = Guid.CreateVersion7();
        var machine = host.Registry.Excavator(new Excavated(site)).Machine;
        host.SiteOf[MaintenanceHost.Mechanic] = site;
        var plan = await Json(await Send(admin, HttpMethod.Post, Url("plans"), new
        {
            name = "Excavators",
            assetId = machine,
            tasks = new object[]
            {
                new { name = "Grease", interval = new { days = 45 }, checklist = Array.Empty<string>(), kit = Array.Empty<object>(), estimatedMinutes = 120 },
                new { name = "Belts", interval = new { days = 48 }, checklist = Array.Empty<string>(), kit = Array.Empty<object>() },
                new { name = "Yearly", interval = new { days = 100 }, checklist = Array.Empty<string>(), kit = Array.Empty<object>() },
            },
        }));
        foreach (var task in plan.GetProperty("tasks").EnumerateArray())
        {
            await Send(admin, HttpMethod.Put, Url($"plans/{plan.GetProperty("id").GetGuid()}/baselines"),
                new { taskId = task.GetProperty("id").GetGuid(), assetId = machine, since = Today.AddDays(-40).ToString("yyyy-MM-dd") });
        }

        // The nightly run has already asked for what is due soon, without a stop of the machine.
        await host.Services.GetRequiredService<RaisePreventiveWork>().RunAsync(Ct);

        var response = await Send(admin, HttpMethod.Get, Url("grouping-proposals"));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var proposals = await Json(response);
        var stop = proposals.GetProperty("stops").EnumerateArray().Should().ContainSingle().Which;
        stop.GetProperty("date").GetString().Should().Be(Today.AddDays(5).ToString("yyyy-MM-dd"));
        stop.GetProperty("stopsSaved").GetInt32().Should().Be(1);
        stop.GetProperty("knownMinutes").GetInt32().Should().Be(120);
        stop.GetProperty("itemsOfUnknownDuration").GetInt32().Should().Be(1);
        stop.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()).Should().Equal("Grease", "Belts");
        stop.GetProperty("items")[1].GetProperty("daysEarly").GetInt32().Should().Be(3);
        stop.GetProperty("items")[1].GetProperty("sacrificedPercent").GetDecimal().Should().Be(6.3m);
        (await Send(admin, HttpMethod.Get, Url("grouping-proposals?tolerance=31"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var chosen = stop.GetProperty("items").EnumerateArray().Select(i => new { kind = i.GetProperty("kind").GetString(), id = i.GetProperty("id").GetGuid() }).ToArray();
        var people = await Json(await Send(admin, HttpMethod.Get, Url($"grouping-proposals/mechanics?siteId={site}")));
        people.GetProperty("people").EnumerateArray().Select(p => p.GetProperty("subject").GetString()).Should().Contain(MaintenanceHost.Mechanic);
        object Accept(int inDays) => new
        {
            assetId = machine,
            plan = new { start = $"{Today.AddDays(inDays):yyyy-MM-dd}T08:00:00Z", end = $"{Today.AddDays(inDays):yyyy-MM-dd}T12:00:00Z", mechanics = new[] { MaintenanceHost.Mechanic } },
            items = chosen,
        };
        (await Send(admin, HttpMethod.Post, Url("grouping-proposals/accept"), Accept(6))).StatusCode.Should().Be(HttpStatusCode.BadRequest, "the first item is due in five days");

        var accepted = await Send(admin, HttpMethod.Post, Url("grouping-proposals/accept"), Accept(5));

        accepted.StatusCode.Should().Be(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync(Ct));
        (await Json(accepted)).GetProperty("workOrders").GetArrayLength().Should().Be(2);
        var orders = (await Json(await Send(admin, HttpMethod.Get, Url("work-orders")))).GetProperty("items").EnumerateArray().Where(o => o.GetProperty("assetId").GetGuid() == machine).ToList();
        orders.Should().HaveCount(2).And.OnlyContain(o => o.GetProperty("status").GetString() == "scheduled" && o.GetProperty("downtimeRequired").GetBoolean());
        (await Send(admin, HttpMethod.Post, Url("grouping-proposals/accept"), Accept(5))).StatusCode.Should().Be(HttpStatusCode.Conflict, "they are planned now");
        (await Json(await Send(admin, HttpMethod.Get, Url("grouping-proposals")))).GetProperty("stops").GetArrayLength().Should().Be(0);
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
