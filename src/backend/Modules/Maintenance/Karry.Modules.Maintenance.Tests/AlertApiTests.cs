using System.Net;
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

/// <summary>Procurement alerts over HTTP and by the nightly run (US-P4-MNT-12).</summary>
[Trait("Story", "US-P4-MNT-12")]
public sealed class AlertApiTests(MaintenanceHost host) : IClassFixture<MaintenanceHost>
{
    private static readonly string[] Excavators = ["excavator"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Uri Route(string path) => new($"/api/v1/maintenance/{path}", UriKind.Relative);

    /// <summary>A company with a machine and a part rated in days, delivered in ten.</summary>
    private sealed record Yard(Guid Tenant, string Token, Guid Machine, Guid Part);

    [Fact]
    public async Task A_part_fitted_with_too_little_life_left_is_told_at_once_and_its_order_is_followed_to_the_end()
    {
        var yard = await YardAsync();
        await FitAsync(yard, daysAgo: 90);

        var alert = (await AlertsAsync(yard)).Should().ContainSingle().Which;
        var figures = alert.GetProperty("figures");
        figures.GetProperty("daysLeft").GetInt32().Should().Be(10);
        figures.GetProperty("leadTimeDays").GetInt32().Should().Be(10);
        figures.GetProperty("orderBy").GetString().Should().Be(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-7).ToString("yyyy-MM-dd"));
        var id = alert.GetProperty("id").GetGuid();

        (await ActAsync(yard, id, new AlertActionInput("order", null, null))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ActAsync(yard, id, new AlertActionInput("order", "PO-7", null))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ActAsync(yard, id, new AlertActionInput("acknowledge", null, null))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await SendAsync(HttpMethod.Put, Route($"alerts/{id}/stock"), yard.Token, new AlertStockInput(true))).StatusCode.Should().Be(HttpStatusCode.OK);
        await ActAsync(yard, id, new AlertActionInput("receive", null, null));
        await ActAsync(yard, id, new AlertActionInput("close", null, null));

        (await AlertsAsync(yard)).Should().BeEmpty();
        var finished = (await AlertsAsync(yard, "?includeFinished=true")).Should().ContainSingle().Which;
        finished.GetProperty("status").GetString().Should().Be("closed");
        finished.GetProperty("orderReference").GetString().Should().Be("PO-7");
        finished.GetProperty("inStock").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task The_run_raises_it_once_at_the_threshold_and_never_again_for_that_part()
    {
        var yard = await YardAsync();
        var fitted = await FitAsync(yard, daysAgo: 82);
        (await AlertsAsync(yard)).Should().BeEmpty("18 days left, 10 to deliver and 7 of buffer: one day too early");

        var saved = await SendAsync(HttpMethod.Put, Route("settings"), yard.Token, new MaintenanceSettingsInput(8));
        saved.StatusCode.Should().Be(HttpStatusCode.OK);
        var run = host.Services.GetRequiredService<RaiseProcurementAlerts>();
        await Task.WhenAll(run.RunAsync(Ct), run.RunAsync(Ct));
        await run.RunAsync(Ct);

        var alert = (await AlertsAsync(yard)).Should().ContainSingle().Which;
        alert.GetProperty("figures").GetProperty("bufferDays").GetInt32().Should().Be(8);
        var removal = new { reason = "preventive", readings = Array.Empty<object>() };
        (await SendAsync(HttpMethod.Post, Route($"components/{fitted}/removal"), yard.Token, removal)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await AlertsAsync(yard)).Should().BeEmpty("the part is off");
        await run.RunAsync(Ct);
        (await AlertsAsync(yard, "?includeFinished=true")).Should().ContainSingle();
    }

    [Fact]
    public async Task A_company_without_maintenance_gets_no_alert_from_the_run()
    {
        var yard = await YardAsync();
        await FitAsync(yard, daysAgo: 82);
        await SendAsync(HttpMethod.Put, Route("settings"), yard.Token, new MaintenanceSettingsInput(30));
        host.WithoutMaintenance.Add(yard.Tenant);

        await host.Services.GetRequiredService<RaiseProcurementAlerts>().RunAsync(Ct);

        host.WithoutMaintenance.Remove(yard.Tenant);
        (await AlertsAsync(yard)).Should().BeEmpty();
    }

    [Fact]
    public async Task Another_site_does_not_see_it_and_a_reader_may_not_act()
    {
        var site = Guid.CreateVersion7();
        var yard = await YardAsync(site);
        await FitAsync(yard, daysAgo: 90);
        var id = (await AlertsAsync(yard))[0].GetProperty("id").GetGuid();
        var mechanic = yard with { Token = TestTokens.ForTenant(yard.Tenant, subject: MaintenanceHost.Mechanic) };
        var manager = yard with { Token = TestTokens.ForTenant(yard.Tenant, subject: MaintenanceHost.SiteManager) };

        (await SendAsync(HttpMethod.Get, Route("alerts"), mechanic.Token)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        host.SiteOf[MaintenanceHost.SiteManager] = Guid.CreateVersion7();
        (await AlertsAsync(manager)).Should().BeEmpty();
        (await ActAsync(manager, id, new AlertActionInput("acknowledge", null, null))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Put, Route("settings"), manager.Token, new MaintenanceSettingsInput(1))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_alert_is_told_once_and_its_passed_date_once_more()
    {
        var yard = await YardAsync();
        await FitAsync(yard, daysAgo: 90);
        var id = (await AlertsAsync(yard))[0].GetProperty("id").GetString()!;
        var run = host.Services.GetRequiredService<RaiseProcurementAlerts>();

        await run.RunAsync(Ct);
        await run.RunAsync(Ct);

        await DeliverAsync();

        var told = host.Notices.Published.Where(n => n.Parameters["alertId"] == id).Select(n => n.Type).Order().ToList();
        told.Should().Equal("maintenance.order_overdue", "maintenance.part_to_order");
    }

    /// <summary>What the worker's dispatcher does in production: hands the waiting events to their subscribers.</summary>
    private async Task DeliverAsync() =>
        await host.Services.GetRequiredService<OutboxDispatcher<MaintenanceDbContext>>().DispatchPendingAsync(int.MaxValue, Ct);

    private async Task<Yard> YardAsync(Guid? site = null)
    {
        var slug = $"m-{Guid.NewGuid():N}"[..20];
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
            lives = new[] { new { unit = "days", amount = 100 } },
        });
        var machine = host.Registry.Excavator(new Excavated(site ?? Guid.CreateVersion7())).Machine;
        return new Yard(tenant, token, machine, (await Json(part)).GetProperty("id").GetGuid());
    }

    private async Task<Guid> FitAsync(Yard yard, int daysAgo)
    {
        var fitted = await SendAsync(HttpMethod.Post, Route($"assets/{yard.Machine}/components"), yard.Token, new
        {
            componentTypeId = yard.Part,
            position = "Tapis",
            installedAt = DateTimeOffset.UtcNow.AddDays(-daysAgo),
            readings = Array.Empty<object>(),
        });
        fitted.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(fitted)).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> ActAsync(Yard yard, Guid alert, AlertActionInput step) =>
        SendAsync(HttpMethod.Post, Route($"alerts/{alert}/actions"), yard.Token, step);

    private async Task<IReadOnlyList<JsonElement>> AlertsAsync(Yard yard, string query = "")
    {
        var listed = await SendAsync(HttpMethod.Get, Route($"alerts{query}"), yard.Token);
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
