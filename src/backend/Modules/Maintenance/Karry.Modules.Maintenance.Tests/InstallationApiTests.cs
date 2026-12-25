using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.FieldOps.Contracts;
using Karry.Testing;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>Parts fitted on machines over HTTP (US-P4-MNT-02 and 03): site by site, the cost masked, the life computed.</summary>
[Trait("Story", "US-P4-MNT-02")]
public sealed class InstallationApiTests(MaintenanceHost host) : IClassFixture<MaintenanceHost>
{
    private static readonly DateTimeOffset Fitted = new(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Uri Route(string path) => new($"/api/v1/maintenance/{path}", UriKind.Relative);

    private static Uri Parts(Workshop shop) => Route($"assets/{shop.Machine}/components");

    private static Uri Removal(JsonElement fitted) => Route($"components/{fitted.GetProperty("id").GetGuid()}/removal");

    /// <summary>A company with one machine on one site and one part of its catalogue.</summary>
    private sealed record Workshop(Guid Tenant, string Token, Guid Machine, Guid Meter, Guid Part);

    /// <summary>What a workshop differs by.</summary>
    private sealed record Setup
    {
        public Guid Site { get; init; } = Guid.CreateVersion7();

        public string PartFor { get; init; } = "excavator";

        public bool Disposed { get; init; }
    }

    private sealed record Read(Guid MeterId, decimal Value);

    private sealed record Fit
    {
        public required Guid ComponentTypeId { get; init; }

        public string Position { get; init; } = "Godet";

        public DateTimeOffset? InstalledAt { get; init; } = Fitted;

        public required IReadOnlyList<Read> Readings { get; init; }

        public decimal? CostAmount { get; init; }

        public string? CostCurrency { get; init; }
    }

    private sealed record Off
    {
        public DateTimeOffset RemovedAt { get; init; } = Fitted.AddDays(30);

        public string Reason { get; init; } = "worn";

        public decimal WearMm { get; init; } = 12.5m;

        public required IReadOnlyList<Read> Readings { get; init; }
    }

    private static Fit Fitting(Workshop shop) => new() { ComponentTypeId = shop.Part, Readings = [new Read(shop.Meter, 1_000m)] };

    private static Off TakenOff(Read reading) => new() { Readings = [reading] };

    [Fact]
    public async Task A_part_is_fitted_and_taken_off_and_says_how_long_it_lasted_across_a_new_meter()
    {
        var shop = await WorkshopAsync();
        var fitted = await SendAsync(HttpMethod.Post, Parts(shop), shop.Token, Fitting(shop) with { CostAmount = 1234.5m, CostCurrency = "tnd" });
        fitted.StatusCode.Should().Be(HttpStatusCode.Created);
        var takingOff = Removal(await Json(fitted));
        host.Registry.Replaced(new Replacement(shop.Meter, Fitted.AddDays(10), Before: 1_200m, After: 0m));

        var removed = await SendAsync(HttpMethod.Post, takingOff, shop.Token, TakenOff(new Read(shop.Meter, 150m)));

        removed.StatusCode.Should().Be(HttpStatusCode.OK);
        var removal = (await Json(removed)).GetProperty("removal");
        removal.GetProperty("achieved")[0].GetProperty("amount").GetDecimal().Should().Be(350m);
        removal.GetProperty("achieved")[1].GetProperty("amount").GetDecimal().Should().Be(30m);
        var listed = (await Items(await SendAsync(HttpMethod.Get, Parts(shop), shop.Token))).Should().ContainSingle().Which;
        listed.GetProperty("costAmount").GetDecimal().Should().Be(1234.5m);
        listed.GetProperty("part").GetProperty("ratedLives")[0].GetProperty("amount").GetDecimal().Should().Be(250.5m);
        (await SendAsync(HttpMethod.Post, takingOff, shop.Token, TakenOff(new Read(shop.Meter, 150m)))).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_position_holds_one_part_until_it_is_taken_off()
    {
        var shop = await WorkshopAsync();
        var first = await Json(await SendAsync(HttpMethod.Post, Parts(shop), shop.Token, Fitting(shop)));

        var second = await SendAsync(HttpMethod.Post, Parts(shop), shop.Token, Fitting(shop) with { Position = " godet " });

        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(second)).GetProperty("code").GetString().Should().Be("maintenance.position_taken");
        await SendAsync(HttpMethod.Post, Removal(first), shop.Token, TakenOff(new Read(shop.Meter, 1_100m)));
        (await SendAsync(HttpMethod.Post, Parts(shop), shop.Token, Fitting(shop) with { Readings = [new Read(shop.Meter, 1_100m)] })).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Theory]
    [InlineData("no reading", "maintenance.reading_missing")]
    [InlineData("another meter", "maintenance.reading_unknown")]
    [InlineData("retired machine", "maintenance.machine_disposed")]
    [InlineData("wrong machine type", "maintenance.part_not_for_machine")]
    public async Task A_fitting_that_cannot_be_says_why(string what, string code)
    {
        var shop = await WorkshopAsync(new Setup { PartFor = what == "wrong machine type" ? "crusher-jaw" : "excavator", Disposed = what == "retired machine" });
        IReadOnlyList<Read> readings = what switch
        {
            "no reading" => [],
            "another meter" => [new Read(Guid.NewGuid(), 1m)],
            _ => [new Read(shop.Meter, 1m)],
        };

        var refused = await SendAsync(HttpMethod.Post, Parts(shop), shop.Token, Fitting(shop) with { InstalledAt = null, Readings = readings });

        refused.IsSuccessStatusCode.Should().BeFalse();
        (await Json(refused)).GetProperty("code").GetString().Should().Be(code);
    }

    [Fact]
    public async Task A_mechanic_of_the_site_reads_without_the_cost_and_another_sites_machine_is_not_there()
    {
        var site = Guid.CreateVersion7();
        var shop = await WorkshopAsync(new Setup { Site = site });
        host.SiteOf[MaintenanceHost.Mechanic] = site;
        await SendAsync(HttpMethod.Post, Parts(shop), shop.Token, Fitting(shop) with { CostAmount = 80m, CostCurrency = "TND" });
        var mechanic = TestTokens.ForTenant(shop.Tenant, subject: MaintenanceHost.Mechanic);

        var seen = (await Items(await SendAsync(HttpMethod.Get, Parts(shop), mechanic))).Should().ContainSingle().Which;

        seen.TryGetProperty("costAmount", out _).Should().BeFalse();
        seen.GetProperty("maskedFields").EnumerateArray().Select(f => f.GetString()).Should().Equal("costAmount", "costCurrency");
        var elsewhere = shop with { Machine = host.Registry.Excavator(new Excavated(Guid.CreateVersion7())).Machine };
        (await SendAsync(HttpMethod.Get, Parts(elsewhere), mechanic)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Post, Parts(shop), mechanic, Fitting(shop) with { Position = "Lame" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_site_manager_fits_parts_but_may_not_write_what_they_cost()
    {
        var site = Guid.CreateVersion7();
        var shop = await WorkshopAsync(new Setup { Site = site });
        host.SiteOf[MaintenanceHost.SiteManager] = site;
        var manager = TestTokens.ForTenant(shop.Tenant, subject: MaintenanceHost.SiteManager);

        var priced = await SendAsync(HttpMethod.Post, Parts(shop), manager, Fitting(shop) with { CostAmount = 80m, CostCurrency = "TND" });
        var unpriced = await SendAsync(HttpMethod.Post, Parts(shop), manager, Fitting(shop));

        priced.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        unpriced.StatusCode.Should().Be(HttpStatusCode.Created);
        (await Json(await SendAsync(HttpMethod.Get, Parts(shop), manager))).GetProperty("priceable").GetBoolean().Should().BeFalse();
        (await Json(await SendAsync(HttpMethod.Get, Parts(shop), shop.Token))).GetProperty("priceable").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task A_meter_taken_out_for_good_is_not_asked_for()
    {
        var shop = await WorkshopAsync();
        host.Registry.SecondMeter(new MeterState(shop.Machine, "replaced"));
        host.Registry.SecondMeter(new MeterState(shop.Machine, "failed"));

        var fitted = await SendAsync(HttpMethod.Post, Parts(shop), shop.Token, Fitting(shop));

        fitted.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    [Trait("Story", "US-P4-MNT-04")]
    public async Task A_part_on_the_machine_says_how_many_days_it_has_left_and_from_what()
    {
        var shop = await WorkshopAsync();
        await SendAsync(HttpMethod.Post, Parts(shop), shop.Token, Fitting(shop));
        host.Field.Worked(shop.Machine, Enumerable.Repeat(10m, 8));
        host.Field.Showed(shop.Machine, new MeterReadingPoint(DateTimeOffset.UtcNow.AddHours(-1), 1_100.5m));

        var listed = (await Items(await SendAsync(HttpMethod.Get, Parts(shop), shop.Token))).Should().ContainSingle().Which;

        var remaining = listed.GetProperty("remaining");
        remaining.GetProperty("formulaVersion").GetString().Should().Be("rul-2");
        var hours = remaining.GetProperty("limiting");
        hours.GetProperty("days").GetInt32().Should().Be(15);
        hours.GetProperty("input").GetProperty("used").GetDecimal().Should().Be(100.5m);
        hours.GetProperty("input").GetProperty("rate").GetProperty("perDay").GetDecimal().Should().Be(10m);
    }

    [Fact]
    [Trait("Story", "US-P4-MNT-05")]
    public async Task A_failed_meter_dates_a_part_the_same_on_the_machine_and_in_the_outlook()
    {
        var shop = await WorkshopAsync();
        await SendAsync(HttpMethod.Post, Parts(shop), shop.Token, Fitting(shop) with { InstalledAt = DateTimeOffset.UtcNow.AddDays(-20) });
        host.Field.Worked(shop.Machine, Enumerable.Repeat(10m, 8));
        host.Registry.Failed(shop.Meter, DateTimeOffset.UtcNow.AddDays(-5), 1_100.5m);

        var listed = (await Items(await SendAsync(HttpMethod.Get, Parts(shop), shop.Token))).Single();
        var outlook = await Json(await SendAsync(HttpMethod.Get, Route("replacement-outlook"), shop.Token));

        listed.GetProperty("remaining").GetProperty("limiting").GetProperty("days").GetInt32().Should().Be(10, "100.5 hours counted and 5 working days of 10 hours, of 250.5");
        outlook.GetProperty("replacements").EnumerateArray().Should().ContainSingle()
            .Which.GetProperty("date").GetString().Should().Be(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10).ToString("yyyy-MM-dd"));
    }

    [Fact]
    [Trait("Story", "US-P4-MNT-05")]
    public async Task A_failure_that_was_repaired_says_nothing_of_the_next_one()
    {
        var shop = await WorkshopAsync();
        host.Registry.Failed(shop.Meter, DateTimeOffset.UtcNow.AddDays(-60), 500m);
        host.Registry.Repaired(shop.Meter, DateTimeOffset.UtcNow.AddDays(-50));
        await SendAsync(HttpMethod.Post, Parts(shop), shop.Token, Fitting(shop) with { InstalledAt = DateTimeOffset.UtcNow.AddDays(-20) });
        host.Field.Worked(shop.Machine, Enumerable.Repeat(10m, 8));
        host.Field.Showed(shop.Machine, new MeterReadingPoint(DateTimeOffset.UtcNow.AddDays(-5), 1_100.5m));
        host.Registry.MarkedFailed(shop.Meter);

        var listed = (await Items(await SendAsync(HttpMethod.Get, Parts(shop), shop.Token))).Single();

        listed.GetProperty("remaining").GetProperty("limiting").GetProperty("input").GetProperty("used").GetDecimal().Should().Be(150.5m, "the last value it showed and the five working days since that reading, not the 500 of the old failure");
    }

    [Fact]
    [Trait("Story", "US-P4-ANA-01")]
    public async Task The_chart_of_a_part_that_hardly_wears_opens_without_an_end_date()
    {
        var shop = await WorkshopAsync();
        var fitted = await Json(await SendAsync(HttpMethod.Post, Parts(shop), shop.Token, Fitting(shop)));
        host.Field.Worked(shop.Machine, Enumerable.Repeat(0.00001m, 8));
        host.Field.Showed(shop.Machine, new MeterReadingPoint(DateTimeOffset.UtcNow.AddHours(-1), 1_000m));

        var chart = await SendAsync(HttpMethod.Get, Route($"components/{fitted.GetProperty("id").GetGuid()}/trajectory"), shop.Token);

        chart.StatusCode.Should().Be(HttpStatusCode.OK, await chart.Content.ReadAsStringAsync(Ct));
        (await Json(chart)).GetProperty("orderBy").ValueKind.Should().Be(JsonValueKind.Null);
    }

    private async Task<Workshop> WorkshopAsync(Setup? asked = null)
    {
        var setup = asked ?? new Setup();
        var slug = $"m-{Guid.NewGuid():N}"[..20];
        var created = await SendAsync(
            HttpMethod.Post, new Uri("/api/v1/tenancy/tenants", UriKind.Relative), TestTokens.ForPlatformOperator(), new { slug, name = $"Carrière {slug}" });
        var tenant = (await Json(created)).GetProperty("id").GetGuid();
        var token = TestTokens.ForTenant(tenant);
        var part = await SendAsync(HttpMethod.Post, Route("component-types"), token, new
        {
            name = "Dents",
            category = "wear-part",
            assetTypes = new[] { setup.PartFor },
            lives = new[] { new { unit = "hours", amount = 250.5m } },
            criticality = "B",
        });
        var (machine, meter) = host.Registry.Excavator(new Excavated(setup.Site, setup.Disposed));
        return new Workshop(tenant, token, machine, meter, (await Json(part)).GetProperty("id").GetGuid());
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

    private static async Task<IReadOnlyList<JsonElement>> Items(HttpResponseMessage response) =>
        [.. (await Json(response)).GetProperty("items").EnumerateArray()];
}
