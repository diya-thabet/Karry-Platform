using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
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

    [Fact]
    [Trait("Story", "US-P4-MNT-13")]
    public async Task The_chosen_alerts_become_the_lines_of_a_purchase_request()
    {
        var site = Guid.CreateVersion7();
        host.Sites.Add(site);
        var yard = await YardAsync(site);
        await FitAsync(yard, daysAgo: 90);
        var id = (await AlertsAsync(yard))[0].GetProperty("id").GetGuid();

        var file = await SendAsync(HttpMethod.Get, Route($"alerts/purchase-request?alertId={id}&language=en"), yard.Token);
        file.StatusCode.Should().Be(HttpStatusCode.OK);
        using var workbook = new XLWorkbook(await file.Content.ReadAsStreamAsync(Ct));
        var sheet = workbook.Worksheet("Purchase request");
        sheet.Row(1).CellsUsed().Select(c => c.GetString()).Should().StartWith(["Part", "Part numbers", "Quantity"]);
        sheet.Cell(2, 1).GetString().Should().Be("Courroie");
        sheet.Cell(2, 3).GetValue<int>().Should().Be(1);
        sheet.Cell(2, 7).GetString().Should().Be(FakeSites.Name);
        sheet.LastRowUsed()!.RowNumber().Should().Be(2);

        var none = await SendAsync(HttpMethod.Get, Route("alerts/purchase-request"), yard.Token);
        none.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var unknown = await SendAsync(HttpMethod.Get, Route($"alerts/purchase-request?alertId={id}&alertId={Guid.CreateVersion7()}"), yard.Token);
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_fitting_is_kept_when_the_look_for_an_alert_fails_and_the_nightly_run_raises_it_later()
    {
        var yard = await YardAsync();
        host.Field.Broken = true;
        try
        {
            await FitAsync(yard, daysAgo: 90);
        }
        finally
        {
            host.Field.Broken = false;
        }

        (await AlertsAsync(yard)).Should().BeEmpty();
        await host.Services.GetRequiredService<RaiseProcurementAlerts>().RunAsync(Ct);
        (await AlertsAsync(yard)).Should().ContainSingle();
    }

    [Fact]
    [Trait("Story", "US-P4-ANA-01")]
    public async Task A_parts_chart_ends_where_its_remaining_life_starts_and_orders_on_the_alerts_day()
    {
        var yard = await YardAsync();
        var fitted = await FitAsync(yard, daysAgo: 90);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        var response = await SendAsync(HttpMethod.Get, Route($"components/{fitted}/trajectory"), yard.Token);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var chart = await Json(response);
        chart.GetProperty("unit").GetString().Should().Be("days");
        chart.GetProperty("rating").GetDecimal().Should().Be(100m);
        var points = chart.GetProperty("points").EnumerateArray().ToList();
        points.Select(p => p.GetProperty("used").GetDecimal()).Should().Equal(0m, 90m);
        points.Should().OnlyContain(p => !p.GetProperty("estimated").GetBoolean());
        chart.GetProperty("projectedEnd").GetString().Should().Be(today.AddDays(10).ToString("yyyy-MM-dd"));
        var alert = (await AlertsAsync(yard)).Single();
        chart.GetProperty("orderBy").GetString().Should().Be(alert.GetProperty("figures").GetProperty("orderBy").GetString());
        (await SendAsync(HttpMethod.Get, Route($"components/{Guid.CreateVersion7()}/trajectory"), yard.Token)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    [Trait("Story", "US-P4-ANA-02")]
    public async Task The_outlook_lists_what_is_replaced_within_90_days_with_its_order_day()
    {
        var site = Guid.CreateVersion7();
        var yard = await YardAsync(site);
        var soon = await FitAsync(yard, daysAgo: 90);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        var response = await SendAsync(HttpMethod.Get, Route($"replacement-outlook?assetType=excavator&siteId={site}"), yard.Token);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var outlook = await Json(response);
        var item = outlook.GetProperty("replacements").EnumerateArray().Should().ContainSingle().Which;
        item.GetProperty("installationId").GetGuid().Should().Be(soon);
        item.GetProperty("date").GetString().Should().Be(today.AddDays(10).ToString("yyyy-MM-dd"));
        item.GetProperty("orderBy").GetString().Should().Be(today.AddDays(-7).ToString("yyyy-MM-dd"));
        item.GetProperty("scheduled").GetBoolean().Should().BeFalse();
        (await Json(await SendAsync(HttpMethod.Get, Route("replacement-outlook?assetType=haul-truck"), yard.Token))).GetProperty("replacements").GetArrayLength().Should().Be(0);
    }

    [Fact]
    [Trait("Story", "US-P4-GRW-01")]
    public async Task A_company_without_maintenance_gets_its_own_counts_and_nothing_else_of_the_module()
    {
        var yard = await YardAsync();
        host.WithoutMaintenance.Add(yard.Tenant);

        var response = await SendAsync(HttpMethod.Get, Route("preview"), yard.Token);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var preview = await Json(response);
        preview.GetProperty("operatingHours").GetDecimal().Should().Be(1240m);
        preview.GetProperty("machines").GetInt64().Should().Be(0, "the fake registry holds its own machines; the real count is the registry's");
        preview.GetProperty("since").GetString().Should().EndWith("-01");
        (await SendAsync(HttpMethod.Get, Route("replacement-outlook"), yard.Token)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Get, Route("component-types"), yard.Token)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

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
