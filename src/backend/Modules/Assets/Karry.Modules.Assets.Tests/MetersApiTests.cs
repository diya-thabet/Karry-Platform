using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Application;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.Assets.Domain;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Assets.Tests;

/// <summary>
/// Meters over HTTP (US-P1-AST-03): an asset gets its type's meters, readings only go forward and are only ever added,
/// each one in the company's ledger (TC-P1-AST-002); a failed meter takes no reading.
/// </summary>
[Trait("Story", "US-P1-AST-03")]
public sealed class MetersApiTests(AssetsHost host) : IClassFixture<AssetsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_asset_gets_its_types_meters_from_zero_installed_on_its_acquisition_date()
    {
        var tenant = await ProvisionAsync();
        var site = await SiteAsync(tenant);

        var truck = await RegisterAsync(tenant, site, "DUM-01", "haul-truck");
        var meters = await Items(await SendAsync(HttpMethod.Get, $"/api/v1/assets/{truck}/meters", Admin(tenant)));

        meters.Select(m => (m.GetProperty("kind").GetString(), m.GetProperty("unit").GetString())).Should().Equal(("hours", "h"), ("km", "km"));
        meters.Should().AllSatisfy(m =>
        {
            m.GetProperty("initialReading").GetDecimal().Should().Be(0m);
            m.GetProperty("installedOn").GetString().Should().Be("2021-03-15");
            m.GetProperty("status").GetString().Should().Be("ok");
            m.GetProperty("offset").GetDecimal().Should().Be(0m);
        });
        (await LedgerCountAsync(tenant, "assets.meter_added.v1")).Should().Be(2);
        (await LedgerCountAsync(tenant, "assets.meter_reading_recorded.v1")).Should().Be(2, "the initial reading opens each history");

        var other = await RegisterAsync(tenant, site, "DIV-01", "other");
        (await Items(await SendAsync(HttpMethod.Get, $"/api/v1/assets/{other}/meters", Admin(tenant)))).Should().BeEmpty();
    }

    [Fact]
    public async Task An_asset_registered_with_its_own_meters_gets_those_and_invalid_ones_stop_the_registration()
    {
        var tenant = await ProvisionAsync();
        var site = await SiteAsync(tenant);

        var used = await RegisterAsync(tenant, site, "PEL-01", "excavator", [new { kind = "hours", initialReading = 12450.5m, installedOn = "2024-06-01" }]);
        var meter = (await Items(await SendAsync(HttpMethod.Get, $"/api/v1/assets/{used}/meters", Admin(tenant)))).Single();
        meter.GetProperty("lastValue").GetDecimal().Should().Be(12450.5m);
        meter.GetProperty("lastReadAt").GetDateTimeOffset().Should().Be(new DateTimeOffset(2024, 6, 1, 0, 0, 0, TimeSpan.Zero));

        foreach (var (input, error) in new (object Meter, string Error)[]
        {
            (new { kind = "litres", initialReading = 0m, installedOn = "2024-06-01" }, "assets.meter_kind_invalid"),
            (new { kind = "hours", initialReading = 1.25m, installedOn = "2024-06-01" }, "assets.reading_invalid"),
            (new { kind = "hours", initialReading = -1m, installedOn = "2024-06-01" }, "assets.reading_invalid"),
            (new { kind = "km", initialReading = 0m, installedOn = "2999-01-01" }, "assets.installed_on_invalid"),
        })
        {
            var response = await SendAsync(HttpMethod.Post, "/api/v1/assets", Admin(tenant), Asset(site, "PEL-02", "excavator", [input]));
            (await Json(response)).GetProperty("code").GetString().Should().Be(error);
        }

        (await ScalarAsync<long>($"SELECT count(*) FROM assets.assets WHERE tenant_id = '{tenant}'")).Should().Be(1, "nothing of a refused registration is saved");
    }

    [Fact]
    public async Task Readings_only_go_forward_and_are_listed_newest_first_page_by_page()
    {
        var tenant = await ProvisionAsync();
        var asset = await RegisterAsync(tenant, await SiteAsync(tenant), "PEL-01", "excavator");
        var meter = await MeterAsync(tenant, asset);
        var monday = new DateTimeOffset(2026, 10, 19, 6, 0, 0, TimeSpan.Zero);

        foreach (var (value, at) in new[] { (100m, monday), (108.5m, monday.AddHours(12)), (108.5m, monday.AddDays(1)) })
        {
            (await Record(tenant, asset, meter, value, at)).StatusCode.Should().Be(HttpStatusCode.Created);
        }

        (await Error(await Record(tenant, asset, meter, 108.4m, monday.AddDays(2)))).Should().Be("assets.reading_decreased");
        (await Error(await Record(tenant, asset, meter, 120m, monday.AddHours(13)))).Should().Be("assets.reading_before_last");
        (await Error(await Record(tenant, asset, meter, 120m, DateTimeOffset.UtcNow.AddHours(1)))).Should().Be("assets.reading_in_future");
        (await Error(await Record(tenant, asset, meter, 120.05m, monday.AddDays(2)))).Should().Be("assets.reading_invalid");

        var first = await Json(await SendAsync(HttpMethod.Get, $"/api/v1/assets/{asset}/meters/{meter}/readings?limit=2", Admin(tenant)));
        first.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("value").GetDecimal()).Should().Equal(108.5m, 108.5m);
        var next = first.GetProperty("nextCursor").GetGuid();
        var rest = await Json(await SendAsync(HttpMethod.Get, $"/api/v1/assets/{asset}/meters/{meter}/readings?limit=2&cursor={next}", Admin(tenant)));
        rest.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("value").GetDecimal()).Should().Equal(100m, 0m);
        rest.GetProperty("nextCursor").ValueKind.Should().Be(JsonValueKind.Null);

        var current = (await Items(await SendAsync(HttpMethod.Get, $"/api/v1/assets/{asset}/meters", Admin(tenant)))).Single();
        current.GetProperty("lastValue").GetDecimal().Should().Be(108.5m);
        (await LedgerCountAsync(tenant, "assets.meter_reading_recorded.v1")).Should().Be(4, "the initial reading and three accepted ones; refused ones leave no trace");
    }

    [Fact]
    public async Task Meter_history_cannot_be_updated_or_deleted_through_the_api_or_the_database()
    {
        // TC-P1-AST-002
        var tenant = await ProvisionAsync();
        var asset = await RegisterAsync(tenant, await SiteAsync(tenant), "PEL-01", "excavator");
        var meter = await MeterAsync(tenant, asset);
        var reading = (await Json(await Record(tenant, asset, meter, 250m, DateTimeOffset.UtcNow.AddMinutes(-5)))).GetProperty("id").GetGuid();

        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete })
        {
            var response = await SendAsync(method, $"/api/v1/assets/{asset}/meters/{meter}/readings/{reading}", Admin(tenant), new { value = 1m });
            response.StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
        }

        foreach (var sql in new[]
        {
            $"UPDATE assets.meter_readings SET value = 1 WHERE id = '{reading}'",
            $"DELETE FROM assets.meter_readings WHERE id = '{reading}'",
        })
        {
            var asApp = () => InTenantAsync(host.Database.App, tenant, sql);
            (await asApp.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
            var asOwner = () => InTenantAsync(host.Database.Owner, tenant, sql);
            (await asOwner.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Contain("append-only");
        }

        (await ScalarAsync<decimal>($"SELECT value FROM assets.meter_readings WHERE id = '{reading}'")).Should().Be(250m);
        (await ScalarAsync<string>($"SELECT payload::jsonb->>'value' FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND payload::jsonb->>'readingId' = '{reading}'"))
            .Should().Be("250", "the reading is in the company's ledger");
    }

    [Fact]
    public async Task A_failed_meter_takes_no_reading_until_it_is_ok_and_replacement_waits_for_phase_2()
    {
        var tenant = await ProvisionAsync();
        var asset = await RegisterAsync(tenant, await SiteAsync(tenant), "PEL-01", "excavator");
        var meter = await MeterAsync(tenant, asset);
        var status = $"/api/v1/assets/{asset}/meters/{meter}/status";

        (await Json(await SendAsync(HttpMethod.Post, status, Admin(tenant), new { status = "failed" }))).GetProperty("status").GetString().Should().Be("failed");
        (await Error(await Record(tenant, asset, meter, 10m, DateTimeOffset.UtcNow))).Should().Be("assets.meter_not_counting");
        await SendAsync(HttpMethod.Post, status, Admin(tenant), new { status = "ok" });
        (await Record(tenant, asset, meter, 10m, DateTimeOffset.UtcNow)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await LedgerCountAsync(tenant, "assets.meter_status_changed.v1")).Should().Be(2);

        var replaced = await SendAsync(HttpMethod.Post, status, Admin(tenant), new { status = "replaced" });
        replaced.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await Error(replaced)).Should().Be("assets.meter_replacement_unavailable");
    }

    [Fact]
    public async Task A_meter_is_added_later_and_a_disposed_asset_takes_neither_meters_nor_readings()
    {
        var tenant = await ProvisionAsync();
        var asset = await RegisterAsync(tenant, await SiteAsync(tenant), "GEN-01", "other");

        var added = await SendAsync(HttpMethod.Post, $"/api/v1/assets/{asset}/meters", Admin(tenant), new { kind = "hours", initialReading = 3.5m });
        added.StatusCode.Should().Be(HttpStatusCode.Created);
        var meter = (await Json(added)).GetProperty("id").GetGuid();

        await SendAsync(HttpMethod.Post, $"/api/v1/assets/{asset}/status", Admin(tenant), new { status = "disposed" });
        (await Error(await SendAsync(HttpMethod.Post, $"/api/v1/assets/{asset}/meters", Admin(tenant), new { kind = "km" }))).Should().Be("assets.asset_disposed");
        (await Error(await Record(tenant, asset, meter, 10m, DateTimeOffset.UtcNow))).Should().Be("assets.asset_disposed");
        (await SendAsync(HttpMethod.Get, $"/api/v1/assets/{asset}/meters", Admin(tenant))).StatusCode.Should().Be(HttpStatusCode.OK, "its history stays readable");
    }

    [Fact]
    public async Task A_meter_is_reached_only_through_its_own_asset_on_the_callers_sites()
    {
        var tenant = await ProvisionAsync();
        var nord = await SiteAsync(tenant, "nord");
        var sud = await SiteAsync(tenant, "sud");
        var onNord = await RegisterAsync(tenant, nord, "PEL-01", "excavator");
        var onSud = await RegisterAsync(tenant, sud, "PEL-02", "excavator");
        var sudMeter = await MeterAsync(tenant, onSud);
        host.SiteOf[AssetsHost.SiteManager] = nord;
        var manager = TestTokens.ForTenant(tenant, AssetsHost.SiteManager);

        (await Error(await Record(tenant, onNord, sudMeter, 10m, DateTimeOffset.UtcNow))).Should().Be("assets.meter_not_found", "the meter belongs to another asset");
        (await SendAsync(HttpMethod.Get, $"/api/v1/assets/{onSud}/meters", manager)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Get, $"/api/v1/assets/{onSud}/meters/{sudMeter}/readings", manager)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Post, $"/api/v1/assets/{onSud}/meters/{sudMeter}/readings", manager, new { value = 10m })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Of_two_readings_saved_at_once_on_one_meter_the_second_is_refused()
    {
        var tenant = await ProvisionAsync();
        var asset = await RegisterAsync(tenant, await SiteAsync(tenant), "PEL-01", "excavator");
        var meter = new MeterId(await MeterAsync(tenant, asset));
        await using var first = Scope(tenant);
        await using var second = Scope(tenant);
        var clock = TimeProvider.System;

        var a = (await first.ServiceProvider.GetRequiredService<IMeterStore>().FindAsync(meter, Ct))!;
        var b = (await second.ServiceProvider.GetRequiredService<IMeterStore>().FindAsync(meter, Ct))!;
        a.Record(clock, 20m, clock.GetUtcNow(), "a").IsSuccess.Should().BeTrue();
        b.Record(clock, 10m, clock.GetUtcNow(), "b").IsSuccess.Should().BeTrue("each saw the initial reading only");

        (await first.ServiceProvider.GetRequiredService<IMeterStore>().TrySaveAsync(a, Ct)).Should().BeTrue();
        (await second.ServiceProvider.GetRequiredService<IMeterStore>().TrySaveAsync(b, Ct)).Should().BeFalse("10 after 20 would make the meter go back");
        (await ScalarAsync<long>($"SELECT count(*) FROM assets.meter_readings WHERE meter_id = '{meter}'")).Should().Be(2);
    }

    [Fact]
    [Trait("Story", "US-P2-FO-01")]
    public async Task The_meter_directory_gives_other_modules_the_meter_its_machine_and_site_only_in_its_company()
    {
        var tenant = await ProvisionAsync();
        var other = await ProvisionAsync();
        var site = await SiteAsync(tenant);
        var asset = await RegisterAsync(tenant, site, "PEL-01", "excavator");
        var meter = await MeterAsync(tenant, asset);

        await using var mine = Scope(tenant);
        await using var theirs = Scope(other);
        var found = await mine.ServiceProvider.GetRequiredService<IMeterDirectory>().FindAsync(meter, Ct);

        found.Should().NotBeNull();
        (found!.MeterId, found.AssetId, found.AssetCode, found.Kind, found.Status).Should().Be((meter, asset, "PEL-01", "hours", "ok"));
        found.Sites.Should().ContainSingle().Which.SiteId.Should().Be(site);
        found.SiteAt(DateTimeOffset.UtcNow).Should().Be(site);
        found.SiteAt(found.Sites[0].From.AddTicks(-1)).Should().BeNull("the machine was on no site before its first assignment");
        (await theirs.ServiceProvider.GetRequiredService<IMeterDirectory>().FindAsync(meter, Ct)).Should().BeNull("another company's meter is invisible");
        (await mine.ServiceProvider.GetRequiredService<IMeterDirectory>().FindAsync(Guid.CreateVersion7(), Ct)).Should().BeNull();
    }

    [Fact]
    public async Task Many_machines_and_their_meter_events_are_read_at_once_only_in_their_company()
    {
        var tenant = await ProvisionAsync();
        var other = await ProvisionAsync();
        var site = await SiteAsync(tenant);
        var first = await RegisterAsync(tenant, site, "PEL-01", "excavator");
        var second = await RegisterAsync(tenant, site, "PEL-02", "excavator");
        var (one, two) = (await MeterAsync(tenant, first), await MeterAsync(tenant, second));
        var at = DateTimeOffset.UtcNow.AddHours(-2);
        (await RecordEvent(tenant, first, one, new { kind = "failed", occurredAt = at, reason = "Counter stuck", photos = Photos(1) })).StatusCode.Should().Be(HttpStatusCode.Created);
        (await RecordEvent(tenant, second, two, new { kind = "failed", occurredAt = at.AddMinutes(-5), reason = "Counter stuck", photos = Photos(1) })).StatusCode.Should().Be(HttpStatusCode.Created);

        await using var mine = Scope(tenant);
        await using var theirs = Scope(other);
        var machines = await mine.ServiceProvider.GetRequiredService<IAssetDirectory>().FindManyAsync([first, second, Guid.CreateVersion7()], Ct);
        var events = await mine.ServiceProvider.GetRequiredService<IMeterEvents>().OfMetersAsync([one, two], Ct);

        machines.Select(m => (m.AssetId, m.Code, m.Sites.Single().SiteId)).Should().BeEquivalentTo([(first, "PEL-01", site), (second, "PEL-02", site)]);
        events.Select(e => e.MeterId).Should().Equal(two, one);
        (await theirs.ServiceProvider.GetRequiredService<IAssetDirectory>().FindManyAsync([first, second], Ct)).Should().BeEmpty();
        (await theirs.ServiceProvider.GetRequiredService<IMeterEvents>().OfMetersAsync([one, two], Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task The_machines_of_a_type_are_listed_in_their_company_only()
    {
        var tenant = await ProvisionAsync();
        var other = await ProvisionAsync();
        var site = await SiteAsync(tenant);
        var first = await RegisterAsync(tenant, site, "PEL-01", "excavator");
        await RegisterAsync(tenant, site, "CAM-01", "haul-truck");

        await using var mine = Scope(tenant);
        await using var theirs = Scope(other);
        var found = await mine.ServiceProvider.GetRequiredService<IAssetDirectory>().OfTypeAsync("excavator", Ct);

        found.Select(m => m.AssetId).Should().Equal(first);
        (await theirs.ServiceProvider.GetRequiredService<IAssetDirectory>().OfTypeAsync("excavator", Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_directory_that_cannot_list_a_type_says_so()
    {
        var asked = () => ((IAssetDirectory)new Unlisted()).OfTypeAsync("excavator", Ct);

        await asked.Should().ThrowAsync<NotSupportedException>();
    }

    private sealed class Unlisted : IAssetDirectory
    {
        public Task<AssetSummary?> FindAsync(Guid assetId, CancellationToken cancellationToken) => Task.FromResult<AssetSummary?>(null);
    }

    [Fact]
    [Trait("Story", "US-P2-AST-01")]
    [Trait("TestCase", "TC-P2-FO-009")]
    public async Task A_replacement_keeps_usage_continuous_by_an_offset_and_is_ledgered_with_its_reason_and_photos()
    {
        var tenant = await ProvisionAsync();
        var asset = await RegisterAsync(tenant, await SiteAsync(tenant), "PEL-01", "excavator");
        var meter = await MeterAsync(tenant, asset);
        await Record(tenant, asset, meter, 250m, DateTimeOffset.UtcNow.AddHours(-3));
        var at = DateTimeOffset.UtcNow.AddHours(-2);

        var response = await RecordEvent(tenant, asset, meter, new { kind = "replaced", occurredAt = at, valueBefore = 260.5m, valueAfter = 3m, reason = "Counter broken, new one fitted", photos = Photos(2) });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var recorded = await Json(response);
        (recorded.GetProperty("kind").GetString(), recorded.GetProperty("valueBefore").GetDecimal(), recorded.GetProperty("valueAfter").GetDecimal()).Should().Be(("replaced", 260.5m, 3m));
        recorded.GetProperty("recordedBy").GetString().Should().Be("admin-1");
        var state = (await Items(await SendAsync(HttpMethod.Get, $"/api/v1/assets/{asset}/meters", Admin(tenant))))[0];
        (state.GetProperty("offset").GetDecimal(), state.GetProperty("lastValue").GetDecimal(), state.GetProperty("status").GetString()).Should().Be((257.5m, 3m, "ok"));
        (await Record(tenant, asset, meter, 4m, DateTimeOffset.UtcNow)).StatusCode.Should().Be(HttpStatusCode.Created, "the new meter counts from its initial value");
        (await Items(await SendAsync(HttpMethod.Get, $"/api/v1/assets/{asset}/meters/{meter}/events", Admin(tenant)))).Should().ContainSingle()
            .Which.GetProperty("photos").EnumerateArray().Select(p => p.GetString()).Should().Equal(Photos(2));
        (await ScalarAsync<string>($"SELECT payload::jsonb->>'reason' FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'assets.meter_event_recorded.v1'"))
            .Should().Be("Counter broken, new one fitted");
    }

    [Fact]
    [Trait("Story", "US-P2-AST-02")]
    public async Task A_failed_meter_takes_no_reading_until_a_repair_reading_and_a_reset_needs_both_values()
    {
        var tenant = await ProvisionAsync();
        var asset = await RegisterAsync(tenant, await SiteAsync(tenant), "PEL-01", "excavator");
        var meter = await MeterAsync(tenant, asset);
        await Record(tenant, asset, meter, 100m, DateTimeOffset.UtcNow.AddHours(-5));

        (await RecordEvent(tenant, asset, meter, Event("failed", -4, before: 101m))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await Error(await Record(tenant, asset, meter, 102m, DateTimeOffset.UtcNow))).Should().Be("assets.meter_not_counting");
        (await Error(await RecordEvent(tenant, asset, meter, Event("failed", -3)))).Should().Be("assets.meter_not_counting");
        (await Error(await RecordEvent(tenant, asset, meter, Event("repaired", -3)))).Should().Be("assets.meter_event_values");
        (await RecordEvent(tenant, asset, meter, Event("repaired", -3, after: 140m))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await Error(await RecordEvent(tenant, asset, meter, Event("repaired", -2, after: 141m)))).Should().Be("assets.meter_not_failed");
        (await Error(await RecordEvent(tenant, asset, meter, Event("reset", -2, before: 150m)))).Should().Be("assets.meter_event_values");
        (await Error(await RecordEvent(tenant, asset, meter, Event("reset", -2, before: 139m, after: 0m)))).Should().Be("assets.reading_decreased");

        (await Items(await SendAsync(HttpMethod.Get, $"/api/v1/assets/{asset}/meters/{meter}/events", Admin(tenant))))
            .Select(e => (e.GetProperty("kind").GetString(), e.GetProperty("valueBefore").ValueKind == JsonValueKind.Null ? (decimal?)null : e.GetProperty("valueBefore").GetDecimal(),
                e.GetProperty("valueAfter").ValueKind == JsonValueKind.Null ? (decimal?)null : e.GetProperty("valueAfter").GetDecimal()))
            .Should().Equal(("failed", 101m, null), ("repaired", null, 140m));
        (await LedgerCountAsync(tenant, "assets.meter_event_recorded.v1")).Should().Be(2);
    }

    [Theory]
    [InlineData("kind", "\"moved\"", "assets.meter_event_invalid")]
    [InlineData("reason", "\"short\"", "assets.meter_event_reason")]
    [InlineData("photos", "[]", "assets.meter_event_photos")]
    [InlineData("photos", "[\"sha256:abc\"]", "assets.meter_event_photos")]
    [InlineData("occurredAt", "null", "assets.meter_event_time")]
    [InlineData("occurredAt", "\"2999-01-01T00:00:00Z\"", "assets.reading_in_future")]
    [InlineData("occurredAt", "\"2020-01-01T00:00:00Z\"", "assets.reading_before_last")]
    [InlineData("valueAfter", "1.25", "assets.reading_invalid")]
    public async Task A_meter_event_out_of_its_rules_is_refused_and_nothing_is_saved(string field, string json, string error)
    {
        var tenant = await ProvisionAsync();
        var asset = await RegisterAsync(tenant, await SiteAsync(tenant), "PEL-01", "excavator");
        var meter = await MeterAsync(tenant, asset);
        var body = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(Event("reset", -1, before: 10m, after: 0m)))!.AsObject();
        body[field] = System.Text.Json.Nodes.JsonNode.Parse(json);

        (await Error(await RecordEvent(tenant, asset, meter, body))).Should().Be(error);
        (await ScalarAsync<long>($"SELECT count(*) FROM assets.meter_events WHERE tenant_id = '{tenant}'")).Should().Be(0);
    }

    [Fact]
    [Trait("Story", "US-P2-AST-01")]
    public async Task Meter_events_cannot_be_changed_and_other_modules_read_them_only_in_their_company()
    {
        var tenant = await ProvisionAsync();
        var other = await ProvisionAsync();
        var asset = await RegisterAsync(tenant, await SiteAsync(tenant), "PEL-01", "excavator");
        var meter = await MeterAsync(tenant, asset);
        var at = new DateTimeOffset(DateTimeOffset.UtcNow.AddMinutes(-30).Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);
        var id = (await Json(await RecordEvent(tenant, asset, meter, new { kind = "reset", occurredAt = at, valueBefore = 9_999_999.9m, valueAfter = 0m, reason = "Rollover of the counter", photos = Photos(1) })))
            .GetProperty("id").GetGuid();

        foreach (var sql in new[] { $"UPDATE assets.meter_events SET reason = 'changed afterwards' WHERE id = '{id}'", $"DELETE FROM assets.meter_events WHERE id = '{id}'" })
        {
            var asApp = () => InTenantAsync(host.Database.App, tenant, sql);
            (await asApp.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
            var asOwner = () => InTenantAsync(host.Database.Owner, tenant, sql);
            (await asOwner.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Contain("append-only");
        }

        await using var mine = Scope(tenant);
        await using var theirs = Scope(other);
        (await mine.ServiceProvider.GetRequiredService<IMeterEvents>().OfMeterAsync(meter, Ct)).Should().ContainSingle()
            .Which.Should().Be(new MeterEventSummary(id, meter, "reset", at, 9_999_999.9m, 0m));
        (await theirs.ServiceProvider.GetRequiredService<IMeterEvents>().OfMeterAsync(meter, Ct)).Should().BeEmpty("another company's events are invisible");
        (await SendAsync(HttpMethod.Get, $"/api/v1/assets/{asset}/meters/{meter}/events", Admin(other))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    [Trait("Story", "US-P2-AST-01")]
    public async Task A_meter_event_photo_is_uploaded_first_read_back_by_its_fingerprint_and_an_event_cannot_name_one_that_is_not_there()
    {
        var tenant = await ProvisionAsync();
        var other = await ProvisionAsync();
        var asset = await RegisterAsync(tenant, await SiteAsync(tenant), "PEL-01", "excavator");
        var meter = await MeterAsync(tenant, asset);

        var upload = await UploadAsync(tenant, asset, meter, Png, "image/png");
        upload.StatusCode.Should().Be(HttpStatusCode.OK);
        var photo = (await Json(upload)).GetProperty("photo").GetString()!;
        photo.Should().Be("sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Png)));
        var read = await SendAsync(HttpMethod.Get, $"/api/v1/assets/{asset}/meters/{meter}/evidence/{photo["sha256:".Length..]}", Admin(tenant));
        read.StatusCode.Should().Be(HttpStatusCode.OK);
        (await read.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(Png);
        read.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        (await SendAsync(HttpMethod.Get, $"/api/v1/assets/{asset}/meters/{meter}/evidence/{photo["sha256:".Length..]}", Admin(other))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Get, $"/api/v1/assets/{asset}/meters/{meter}/evidence/{new string('b', 64)}", Admin(tenant))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Get, $"/api/v1/assets/{asset}/meters/{meter}/evidence/not-a-hash", Admin(tenant))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await Error(await UploadAsync(tenant, asset, meter, "%PDF-1.7"u8.ToArray(), "image/png"))).Should().Be("assets.photo_type_unsupported");
        (await UploadAsync(other, asset, meter, Png, "image/png")).StatusCode.Should().Be(HttpStatusCode.NotFound, "another company's meter is unknown");

        var named = Event("failed", -1);
        (await Error(await RecordEvent(tenant, asset, meter, named, uploaded: false))).Should().Be("assets.meter_event_photo_missing");
        (await RecordEvent(tenant, asset, meter, new { kind = "failed", occurredAt = DateTimeOffset.UtcNow.AddHours(-1), reason = "Display dark since this morning", photos = new[] { photo } }, uploaded: false))
            .StatusCode.Should().Be(HttpStatusCode.Created);
    }

    private static string[] Photos(int count) => [.. Enumerable.Range(0, count).Select(i => "sha256:" + new string((char)('a' + i), 64))];

    private static object Event(string kind, int hours, decimal? before = null, decimal? after = null) => new
    {
        kind,
        occurredAt = DateTimeOffset.UtcNow.AddHours(hours),
        valueBefore = before,
        valueAfter = after,
        reason = "Seen on the machine this morning",
        photos = Photos(1),
    };

    private async Task<HttpResponseMessage> RecordEvent(Guid tenant, Guid asset, Guid meter, object body, bool uploaded = true)
    {
        if (uploaded && System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(body))?["photos"] is System.Text.Json.Nodes.JsonArray photos)
        {
            foreach (var photo in photos.Select(p => p?.GetValueKind() == JsonValueKind.String ? p.GetValue<string>() : null).OfType<string>().Where(MeterRules.IsPhotoReference))
            {
                await host.Files.PutAsync($"tenants/{tenant:D}/assets/meters/{meter:D}/evidence-{photo["sha256:".Length..]}", Png, "image/png", Ct);
            }
        }

        return await SendAsync(HttpMethod.Post, $"/api/v1/assets/{asset}/meters/{meter}/events", Admin(tenant), body);
    }

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R'];

    private async Task<HttpResponseMessage> UploadAsync(Guid tenant, Guid asset, Guid meter, byte[] content, string contentType)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/assets/{asset}/meters/{meter}/evidence") { Content = new ByteArrayContent(content) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Admin(tenant));
        return await host.Client.SendAsync(request, Ct);
    }

    private AsyncServiceScope Scope(Guid tenant)
    {
        var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        return scope;
    }

    private static string Admin(Guid tenant) => TestTokens.ForTenant(tenant, "admin-1");

    private static object Asset(Guid site, string code, string type, object[]? meters = null) => new
    {
        code,
        name = $"Machine {code}",
        type,
        make = "Caterpillar",
        model = "336",
        year = 2021,
        acquiredOn = "2021-03-15",
        siteId = site,
        meters,
    };

    private Task<HttpResponseMessage> Record(Guid tenant, Guid asset, Guid meter, decimal value, DateTimeOffset readAt) =>
        SendAsync(HttpMethod.Post, $"/api/v1/assets/{asset}/meters/{meter}/readings", Admin(tenant), new { value, readAt });

    private async Task<Guid> RegisterAsync(Guid tenant, Guid site, string code, string type, object[]? meters = null)
    {
        var response = await SendAsync(HttpMethod.Post, "/api/v1/assets", Admin(tenant), Asset(site, code, type, meters));
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private async Task<Guid> MeterAsync(Guid tenant, Guid asset) =>
        (await Items(await SendAsync(HttpMethod.Get, $"/api/v1/assets/{asset}/meters", Admin(tenant))))[0].GetProperty("id").GetGuid();

    [Fact]
    public async Task Other_modules_are_told_the_machines_meters_and_that_a_retired_machine_is_retired()
    {
        var tenant = await ProvisionAsync();
        var asset = await RegisterAsync(tenant, await SiteAsync(tenant), "PEL-01", "excavator", [new { kind = "hours", initialReading = 10m, installedOn = "2024-06-01" }]);
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Karry.BuildingBlocks.Tenancy.ITenantContext>().Set(new Karry.SharedKernel.Tenancy.TenantId(tenant));
        var meters = scope.ServiceProvider.GetRequiredService<Contracts.IMeterDirectory>();
        var machines = scope.ServiceProvider.GetRequiredService<Contracts.IAssetDirectory>();

        (await meters.OfAssetAsync(asset, Ct)).Should().ContainSingle().Which.Should().Match<Contracts.MeterSummary>(m => m.Kind == "hours" && m.AssetId == asset);
        (await meters.OfAssetAsync(Guid.CreateVersion7(), Ct)).Should().BeEmpty();
        (await machines.FindAsync(asset, Ct))!.Disposed.Should().BeFalse();
        (await SendAsync(HttpMethod.Post, $"/api/v1/assets/{asset}/status", Admin(tenant), new { status = "disposed" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await machines.FindAsync(asset, Ct))!.Disposed.Should().BeTrue();
    }

    private async Task<Guid> SiteAsync(Guid tenant, string code = "nord")
    {
        var response = await SendAsync(HttpMethod.Post, "/api/v1/organization/sites", Admin(tenant), new
        {
            code,
            name = $"Carrière {code}",
            type = "quarry",
            address = new { line = "Route de Bizerte km 12", city = "Tunis", region = (string?)null, postalCode = "1000", country = "TN" },
            location = new { latitude = 36.8045, longitude = 10.0056 },
            boundary = (object?)null,
            timeZone = "Africa/Tunis",
            currency = (string?)null,
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private async Task<Guid> ProvisionAsync()
    {
        var slug = $"m-{Guid.NewGuid():N}"[..20];
        var response = await SendAsync(HttpMethod.Post, "/api/v1/tenancy/tenants", TestTokens.ForPlatformOperator(), new { slug, name = $"Carrière {slug}" });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (method != HttpMethod.Get)
        {
            request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

    private static async Task<string?> Error(HttpResponseMessage response) => (await Json(response)).GetProperty("code").GetString();

    private static async Task<IReadOnlyList<JsonElement>> Items(HttpResponseMessage response) =>
        [.. (await Json(response)).GetProperty("items").EnumerateArray()];

    private Task<long> LedgerCountAsync(Guid tenant, string eventType) =>
        ScalarAsync<long>($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = '{eventType}'");

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task InTenantAsync(string connectionString, Guid tenant, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{tenant}', true)", connection, transaction))
        {
            await set.ExecuteNonQueryAsync(Ct);
        }

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
