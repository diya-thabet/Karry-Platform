using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Testing;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>The times a machine was down: listed, recorded by hand and corrected (US-P4-MNT-11 AC1).</summary>
[Trait("Story", "US-P4-MNT-11")]
public sealed class DowntimeApiTests(MaintenanceHost host) : IClassFixture<MaintenanceHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Uri Route(string path) => new($"/api/v1/maintenance/{path}", UriKind.Relative);

    private sealed record Yard(string Token, Guid Machine);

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

    private async Task<Yard> YardAsync()
    {
        var slug = $"d-{Guid.NewGuid():N}"[..20];
        var created = await SendAsync(
            HttpMethod.Post, new Uri("/api/v1/tenancy/tenants", UriKind.Relative), TestTokens.ForPlatformOperator(), new { slug, name = $"Carrière {slug}" });
        var tenant = (await Json(created)).GetProperty("id").GetGuid();
        return new Yard(TestTokens.ForTenant(tenant), host.Registry.Excavator(new Excavated(Guid.CreateVersion7())).Machine);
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
