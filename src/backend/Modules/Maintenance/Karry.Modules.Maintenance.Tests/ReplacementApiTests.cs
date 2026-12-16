using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Testing;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>Verifying a replacement takes the old part off and puts the new one on, with the work order (US-P4-MNT-09 AC2).</summary>
[Trait("Story", "US-P4-MNT-09")]
public sealed class ReplacementApiTests(MaintenanceHost host) : IClassFixture<MaintenanceHost>
{
    private static readonly string[] Excavators = ["excavator"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Uri Route(string path) => new($"/api/v1/maintenance/{path}", UriKind.Relative);

    /// <summary>A company with a machine (and its hour meter) and a catalogue part.</summary>
    private enum RatedIn { Days, Hours }

    private sealed record Yard(string Token, Guid Machine, Guid Meter, Guid Part, Guid Site);

    [Fact]
    public async Task Verifying_a_replacement_takes_the_old_part_off_and_puts_the_new_one_on_the_same_position_when_the_work_was_done()
    {
        var yard = await YardAsync(RatedIn.Days);
        var old = await FitAsync(yard, daysAgo: 60);
        var order = await CompletedReplacementAsync(yard, old);

        var verified = await ActAsync(yard, order, "verify", new { replacement = new { serialNumber = "SN-2", reason = "failure" } });

        verified.StatusCode.Should().Be(HttpStatusCode.OK, await verified.Content.ReadAsStringAsync(Ct));
        (await GetAsync(yard, order)).GetProperty("completedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        var parts = (await ListAsync(yard)).OrderBy(p => p.GetProperty("part").GetProperty("installedAt").GetDateTimeOffset()).ToList();
        parts.Should().HaveCount(2);
        parts[0].GetProperty("id").GetGuid().Should().Be(old);
        var removal = parts[0].GetProperty("removal");
        removal.GetProperty("facts").GetProperty("reason").GetString().Should().Be("failure");
        removal.GetProperty("achieved")[0].GetProperty("amount").GetDecimal().Should().Be(60m);
        var fitted = parts[1].GetProperty("part");
        fitted.GetProperty("position").GetString().Should().Be("Tapis");
        fitted.GetProperty("serialNumber").GetString().Should().Be("SN-2");
        parts[1].GetProperty("removal").ValueKind.Should().Be(JsonValueKind.Null);
        fitted.GetProperty("installedAt").GetDateTimeOffset().Should().Be(removal.GetProperty("facts").GetProperty("removedAt").GetDateTimeOffset(), "both at the time the work was done");
    }

    [Fact]
    public async Task A_part_already_taken_off_by_hand_is_not_touched_again_and_the_work_order_is_verified()
    {
        var yard = await YardAsync(RatedIn.Days);
        var old = await FitAsync(yard, daysAgo: 60);
        var order = await CompletedReplacementAsync(yard, old);
        (await SendAsync(HttpMethod.Post, Route($"components/{old}/removal"), yard.Token, new { reason = "worn", readings = Array.Empty<object>() })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await ActAsync(yard, order, "verify")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await ListAsync(yard)).Should().ContainSingle("nothing was fitted by the verification: the part had gone already");
    }

    [Fact]
    public async Task A_part_rated_in_hours_needs_the_meter_read_and_a_refusal_leaves_the_machine_and_the_work_order_as_they_were()
    {
        var yard = await YardAsync(RatedIn.Hours);
        var old = await FitAsync(yard, daysAgo: 60, readings: new[] { new { meterId = yard.Meter, value = 1000 } });
        var order = await CompletedReplacementAsync(yard, old);

        (await ActAsync(yard, order, "verify")).StatusCode.Should().Be(HttpStatusCode.BadRequest, "the meter is not read");
        (await ListAsync(yard)).Should().ContainSingle().Which.GetProperty("removal").ValueKind.Should().Be(JsonValueKind.Null);
        (await GetAsync(yard, order)).GetProperty("status").GetString().Should().Be("completed");

        var read = new { replacement = new { readings = new[] { new { meterId = yard.Meter, value = 1200 } } } };
        (await ActAsync(yard, order, "verify", read)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ListAsync(yard)).Should().HaveCount(2);
        (await GetAsync(yard, order)).GetProperty("status").GetString().Should().Be("verified");
    }

    private async Task<Yard> YardAsync(RatedIn unit)
    {
        var slug = $"r-{Guid.NewGuid():N}"[..20];
        var created = await SendAsync(
            HttpMethod.Post, new Uri("/api/v1/tenancy/tenants", UriKind.Relative), TestTokens.ForPlatformOperator(), new { slug, name = $"Carrière {slug}" });
        var tenant = (await Json(created)).GetProperty("id").GetGuid();
        var token = TestTokens.ForTenant(tenant);
        var part = await SendAsync(HttpMethod.Post, Route("component-types"), token, new
        {
            name = "Courroie",
            category = "wear-part",
            assetTypes = Excavators,
            criticality = "A",
            leadTimeDays = 10,
            lives = new[] { new { unit = unit.ToString().ToLowerInvariant(), amount = 5000 } },
        });
        var site = Guid.CreateVersion7();
        var (machine, meter) = host.Registry.Excavator(new Excavated(site));
        return new Yard(token, machine, meter, (await Json(part)).GetProperty("id").GetGuid(), site);
    }

    private async Task<Guid> FitAsync(Yard yard, int daysAgo, object? readings = null)
    {
        var fitted = await SendAsync(HttpMethod.Post, Route($"assets/{yard.Machine}/components"), yard.Token, new
        {
            componentTypeId = yard.Part,
            position = "Tapis",
            installedAt = DateTimeOffset.UtcNow.AddDays(-daysAgo),
            readings = readings ?? Array.Empty<object>(),
        });
        fitted.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(fitted)).GetProperty("id").GetGuid();
    }

    /// <summary>A replacement work order of the fitted part, taken to completed.</summary>
    private async Task<Guid> CompletedReplacementAsync(Yard yard, Guid old)
    {
        var made = await SendAsync(HttpMethod.Post, Route("work-orders"), yard.Token, new
        {
            assetId = yard.Machine,
            type = "replacement",
            priority = "normal",
            description = "Replace the belt",
            replacesInstallationId = old,
            componentTypeId = yard.Part,
        });
        made.StatusCode.Should().Be(HttpStatusCode.Created);
        var id = (await Json(made)).GetProperty("id").GetGuid();
        var plan = new { start = "2026-12-20T08:00:00Z", end = "2026-12-20T12:00:00Z", mechanics = new[] { MaintenanceHost.Mechanic } };
        host.SiteOf[MaintenanceHost.Mechanic] = yard.Site;
        (await ActAsync(yard, id, "approve")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ActAsync(yard, id, "schedule", new { plan })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ActAsync(yard, id, "start")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ActAsync(yard, id, "complete")).StatusCode.Should().Be(HttpStatusCode.OK);
        return id;
    }

    private Task<HttpResponseMessage> ActAsync(Yard yard, Guid id, string action, object? more = null)
    {
        var body = new Dictionary<string, object?> { ["action"] = action };
        foreach (var property in more?.GetType().GetProperties() ?? [])
        {
            body[property.Name] = property.GetValue(more);
        }

        return SendAsync(HttpMethod.Post, Route($"work-orders/{id}/actions"), yard.Token, body);
    }

    private async Task<JsonElement> GetAsync(Yard yard, Guid id) =>
        await Json(await SendAsync(HttpMethod.Get, Route($"work-orders/{id}"), yard.Token));

    private async Task<IReadOnlyList<JsonElement>> ListAsync(Yard yard)
    {
        var listed = await SendAsync(HttpMethod.Get, Route($"assets/{yard.Machine}/components"), yard.Token);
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
