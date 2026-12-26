using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.FieldOps.Contracts;
using Karry.Testing;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>The times a machine was down: listed, recorded by hand and corrected (US-P4-MNT-11 AC1), by hand and by work orders.</summary>
[Trait("Story", "US-P4-MNT-11")]
public sealed class DowntimeApiTests(MaintenanceHost host) : IClassFixture<MaintenanceHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Uri Route(string path) => new($"/api/v1/maintenance/{path}", UriKind.Relative);

    private sealed record Yard(string Token, Guid Machine, Guid Site);

    [Fact]
    public async Task An_event_is_recorded_by_hand_listed_with_its_cause_and_corrected()
    {
        var yard = await YardAsync();
        // Whole seconds: PostgreSQL keeps microseconds, .NET ticks are finer.
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(-30).ToUnixTimeSeconds());

        var recorded = await SendAsync(HttpMethod.Post, Route("downtime"), yard.Token, new { assetId = yard.Machine, startedAt = start, endedAt = start.AddHours(6), cause = "Electrical", note = " Alternator " });

        recorded.StatusCode.Should().Be(HttpStatusCode.Created);
        var made = await Json(recorded);
        made.GetProperty("cause").GetString().Should().Be("electrical");
        made.GetProperty("source").GetString().Should().Be("manual");
        made.GetProperty("note").GetString().Should().Be("Alternator");
        var id = made.GetProperty("id").GetGuid();
        (await SendAsync(HttpMethod.Put, Route($"downtime/{id}/cause"), yard.Token, new { cause = "weather" })).StatusCode.Should().Be(HttpStatusCode.OK);

        var listed = (await ListAsync(yard)).Should().ContainSingle().Which;

        listed.GetProperty("cause").GetString().Should().Be("weather");
        listed.GetProperty("endedAt").GetDateTimeOffset().Should().Be(start.AddHours(6));
    }

    [Fact]
    public async Task An_event_with_a_cause_that_does_not_exist_or_that_ends_before_it_starts_is_refused()
    {
        var yard = await YardAsync();
        var start = DateTimeOffset.UtcNow.AddHours(-10);

        (await SendAsync(HttpMethod.Post, Route("downtime"), yard.Token, new { assetId = yard.Machine, startedAt = start, cause = "gremlins" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SendAsync(HttpMethod.Post, Route("downtime"), yard.Token, new { assetId = yard.Machine, startedAt = start, endedAt = start.AddHours(-1), cause = "mechanical" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SendAsync(HttpMethod.Post, Route("downtime"), yard.Token, new { assetId = yard.Machine, startedAt = DateTimeOffset.UtcNow.AddDays(1), cause = "mechanical" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SendAsync(HttpMethod.Post, Route("downtime"), yard.Token, new { assetId = Guid.CreateVersion7(), startedAt = start, cause = "mechanical" })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await ListAsync(yard)).Should().BeEmpty();
    }

    [Fact]
    public async Task An_event_still_open_is_listed_without_an_end_and_the_period_is_bounded()
    {
        var yard = await YardAsync();
        (await SendAsync(HttpMethod.Post, Route("downtime"), yard.Token, new { assetId = yard.Machine, startedAt = DateTimeOffset.UtcNow.AddHours(-2), cause = "mechanical" })).StatusCode.Should().Be(HttpStatusCode.Created);

        (await ListAsync(yard)).Should().ContainSingle().Which.TryGetProperty("endedAt", out var end).Should().BeTrue();
        (await SendAsync(HttpMethod.Get, Route($"assets/{yard.Machine}/downtime?from={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-400).ToString("O"))}"), yard.Token)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SendAsync(HttpMethod.Get, Route($"assets/{Guid.CreateVersion7()}/downtime"), yard.Token)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_stop_recorded_as_still_down_is_ended_once_after_it_started_and_the_figures_stop_growing()
    {
        var yard = await YardAsync();
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(-10).ToUnixTimeSeconds());
        var id = (await Json(await SendAsync(HttpMethod.Post, Route("downtime"), yard.Token, new { assetId = yard.Machine, startedAt = start, cause = "mechanical" }))).GetProperty("id").GetGuid();

        (await EndAsync(yard, id, start.AddHours(-1))).StatusCode.Should().Be(HttpStatusCode.BadRequest, "it cannot end before it started");
        (await EndAsync(yard, id, DateTimeOffset.UtcNow.AddHours(1))).StatusCode.Should().Be(HttpStatusCode.BadRequest, "nor in the future");
        (await EndAsync(yard, id, null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var ended = await EndAsync(yard, id, start.AddHours(4).ToOffset(TimeSpan.FromHours(1)));
        ended.StatusCode.Should().Be(HttpStatusCode.OK, await ended.Content.ReadAsStringAsync(Ct));

        (await ListAsync(yard)).Should().ContainSingle().Which.GetProperty("endedAt").GetDateTimeOffset().Should().Be(start.AddHours(4));
        var figures = await Json(await SendAsync(HttpMethod.Get, Route($"kpis?assetType=excavator&siteId={yard.Site}"), yard.Token));
        figures.GetProperty("total").GetProperty("unplannedHours").GetDecimal().Should().Be(4m);
        (await EndAsync(yard, id, start.AddHours(5))).StatusCode.Should().Be(HttpStatusCode.Conflict, "it has ended");
        (await EndAsync(yard, Guid.CreateVersion7(), start.AddHours(5))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_stop_of_a_work_order_is_ended_by_the_work_only()
    {
        var yard = await YardAsync();
        await ActAsync(yard, await ScheduledAsync(yard, type: "corrective", downtimeRequired: true), "start");
        var stop = (await ListAsync(yard)).Should().ContainSingle().Which.GetProperty("id").GetGuid();

        (await EndAsync(yard, stop, DateTimeOffset.UtcNow)).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    private Task<HttpResponseMessage> EndAsync(Yard yard, Guid downtime, DateTimeOffset? endedAt) =>
        SendAsync(HttpMethod.Put, Route($"downtime/{downtime}/end"), yard.Token, new { endedAt });

    [Fact]
    public async Task Work_that_needs_the_machine_stopped_is_one_event_from_its_start_to_its_completion_again_open_on_a_rework()
    {
        var yard = await YardAsync();
        var order = await ScheduledAsync(yard, type: "preventive", downtimeRequired: true);
        (await ListAsync(yard)).Should().BeEmpty("the machine still runs until the work starts");

        await ActAsync(yard, order, "start");
        var open = (await ListAsync(yard)).Should().ContainSingle().Which;
        open.GetProperty("source").GetString().Should().Be("work_order");
        open.GetProperty("cause").GetString().Should().Be("planned_maintenance");
        open.GetProperty("workOrderId").GetGuid().Should().Be(order);
        open.GetProperty("endedAt").ValueKind.Should().Be(JsonValueKind.Null);

        await ActAsync(yard, order, "complete");
        (await ListAsync(yard)).Should().ContainSingle().Which.GetProperty("endedAt").ValueKind.Should().NotBe(JsonValueKind.Null);

        await ActAsync(yard, order, "rework", "not good enough");
        (await ListAsync(yard)).Should().ContainSingle().Which.GetProperty("endedAt").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Work_that_leaves_the_machine_running_makes_no_event_and_a_corrective_one_is_mechanical()
    {
        var yard = await YardAsync();
        await ActAsync(yard, await ScheduledAsync(yard, type: "corrective", downtimeRequired: false), "start");
        (await ListAsync(yard)).Should().BeEmpty();

        await ActAsync(yard, await ScheduledAsync(yard, type: "corrective", downtimeRequired: true), "start");

        (await ListAsync(yard)).Should().ContainSingle().Which.GetProperty("cause").GetString().Should().Be("mechanical");
    }

    [Fact]
    public async Task The_stops_of_the_verified_shifts_are_listed_with_the_recorded_events()
    {
        var yard = await YardAsync();
        var end = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds());
        host.Field.Stopped(yard.Machine, new VerifiedSegment(end.AddHours(-8), end, [new SegmentStoppage("weather", 90)]));

        var stop = (await ListAsync(yard)).Should().ContainSingle().Which;

        stop.GetProperty("source").GetString().Should().Be("shift_stoppage");
        stop.GetProperty("cause").GetString().Should().Be("weather");
        stop.GetProperty("placed").GetBoolean().Should().BeTrue();
        stop.GetProperty("startedAt").GetDateTimeOffset().Should().Be(end.AddMinutes(-90));
    }

    [Fact]
    public async Task The_figures_of_a_type_on_a_site_say_their_version_and_divide_verified_hours_by_failures()
    {
        var yard = await YardAsync();
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddDays(-3).ToUnixTimeSeconds());
        (await SendAsync(HttpMethod.Post, Route("downtime"), yard.Token, new { assetId = yard.Machine, startedAt = start, endedAt = start.AddHours(6), cause = "mechanical" })).StatusCode.Should().Be(HttpStatusCode.Created);
        host.Field.WorkedOn(yard.Machine, DateOnly.FromDateTime(start.UtcDateTime), 100m);

        var response = await SendAsync(HttpMethod.Get, Route($"kpis?assetType=excavator&siteId={yard.Site}"), yard.Token);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var figures = await Json(response);
        figures.GetProperty("formulaVersion").GetString().Should().Be("kpi-1");
        var machine = figures.GetProperty("machines").EnumerateArray().Should().ContainSingle().Which.GetProperty("figures");
        machine.GetProperty("unplannedHours").GetDecimal().Should().Be(6m);
        machine.GetProperty("mttr").GetDecimal().Should().Be(6m);
        machine.GetProperty("mtbf").GetDecimal().Should().Be(100m);
        figures.GetProperty("total").GetProperty("availability").GetDecimal().Should().Be(machine.GetProperty("availability").GetDecimal());
        (await SendAsync(HttpMethod.Get, Route("kpis"), yard.Token)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private async Task<Guid> ScheduledAsync(Yard yard, string type, bool downtimeRequired)
    {
        var made = await SendAsync(HttpMethod.Post, Route("work-orders"), yard.Token, new
        {
            assetId = yard.Machine,
            type,
            priority = "normal",
            description = "Service",
            downtimeRequired,
        });
        made.StatusCode.Should().Be(HttpStatusCode.Created);
        var id = (await Json(made)).GetProperty("id").GetGuid();
        await ActAsync(yard, id, "approve");
        host.SiteOf[MaintenanceHost.Mechanic] = yard.Site;
        var plan = new { start = "2026-12-20T08:00:00Z", end = "2026-12-20T12:00:00Z", mechanics = new[] { MaintenanceHost.Mechanic } };
        (await SendAsync(HttpMethod.Post, Route($"work-orders/{id}/actions"), yard.Token, new { action = "schedule", plan })).StatusCode.Should().Be(HttpStatusCode.OK);
        return id;
    }

    private async Task ActAsync(Yard yard, Guid id, string action, string? reason = null) =>
        (await SendAsync(HttpMethod.Post, Route($"work-orders/{id}/actions"), yard.Token, new { action, reason })).StatusCode.Should().Be(HttpStatusCode.OK);

    private async Task<Yard> YardAsync()
    {
        var slug = $"d-{Guid.NewGuid():N}"[..20];
        var created = await SendAsync(
            HttpMethod.Post, new Uri("/api/v1/tenancy/tenants", UriKind.Relative), TestTokens.ForPlatformOperator(), new { slug, name = $"Carrière {slug}" });
        var tenant = (await Json(created)).GetProperty("id").GetGuid();
        var site = Guid.CreateVersion7();
        return new Yard(TestTokens.ForTenant(tenant), host.Registry.Excavator(new Excavated(site)).Machine, site);
    }

    private async Task<IReadOnlyList<JsonElement>> ListAsync(Yard yard)
    {
        var listed = await SendAsync(HttpMethod.Get, Route($"assets/{yard.Machine}/downtime"), yard.Token);
        listed.StatusCode.Should().Be(HttpStatusCode.OK);
        return [.. (await Json(listed)).GetProperty("items").EnumerateArray()];
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri path, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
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
