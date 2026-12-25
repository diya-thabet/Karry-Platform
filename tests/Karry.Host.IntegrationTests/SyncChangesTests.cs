using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Karry.Testing;

namespace Karry.Host.IntegrationTests;

/// <summary>
/// The field reference data a tablet downloads (US-P1-OFF-03, ADR-0028 §5): a snapshot of its site's data, then the
/// changes since its cursor, rows that left its scope as removes, and never anything of another company.
/// </summary>
[Trait("Story", "US-P1-OFF-03")]
public sealed class SyncChangesTests(SyncHost host) : IClassFixture<SyncHost>
{
    private const string Changes = "/api/v1/sync/changes";

    [Fact]
    [Trait("TestCase", "TC-P1-OFF-003")]
    public async Task A_snapshot_holds_the_tablet_s_site_its_machines_the_materials_and_its_field_users_with_pin_verifiers()
    {
        var a = host.A;
        using var tablet = await host.TabletAsync(a);

        var set = await PullAsync(tablet);

        set.GetProperty("full").GetBoolean().Should().BeTrue();
        var changes = set.GetProperty("changes");
        Ids(changes, "sites").Should().Equal(a.North);
        changes.GetProperty("sites").GetProperty("replace").GetBoolean().Should().BeTrue();
        var site = changes.GetProperty("sites").GetProperty("upserts")[0];
        site.GetProperty("code").GetString().Should().Be("NORD");
        site.GetProperty("type").GetString().Should().Be("quarry");
        site.GetProperty("timeZone").GetString().Should().Be("Africa/Tunis");
        var pattern = changes.GetProperty("shiftPatterns").GetProperty("upserts")[0];
        pattern.GetProperty("effectiveFrom").GetString().Should().Be("2099-01-01");
        pattern.GetProperty("shifts")[0].GetRawText().Should().Be("""{"code":"J","name":"Jour","start":"06:00","end":"18:00","days":["mon","tue"]}""");
        // The site's coming non-working days (P2.5: no shift starts on them), not the past ones nor another site's.
        changes.GetProperty("nonWorkingDays").GetProperty("replace").GetBoolean().Should().BeTrue();
        changes.GetProperty("nonWorkingDays").GetProperty("upserts").EnumerateArray().Select(d => $"{d.GetProperty("date").GetString()} {d.GetProperty("name").GetString()}")
            .Should().Equal("2099-05-01 Fête du travail");
        changes.GetProperty("meterStates").GetProperty("upserts").GetArrayLength().Should().Be(0, "no entry was made yet");
        // Checklists and safety holds (P2.6): whole at every pull, empty while none is published or open.
        foreach (var collection in new[] { "checklistTemplates", "safetyHolds" })
        {
            changes.GetProperty(collection).GetProperty("replace").GetBoolean().Should().BeTrue();
            changes.GetProperty(collection).GetProperty("upserts").GetArrayLength().Should().Be(0);
        }
        Ids(changes, "assets").Should().BeEquivalentTo([a.Excavator, a.Loader]);
        var excavator = changes.GetProperty("assets").GetProperty("upserts").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == a.Excavator);
        excavator.GetProperty("labelCode").GetString().Should().StartWith("KRY1:");
        excavator.GetProperty("status").GetString().Should().Be("active");
        changes.GetProperty("meters").GetProperty("upserts")[0].GetRawText().Should().Be(
            $$$"""{"id":"{{{a.Meter}}}","assetId":"{{{a.Excavator}}}","kind":"hours","unit":"h","status":"ok","office":{"value":"10.0","at":"2026-01-01T00:00:00+00:00"}}""");
        Ids(changes, "materials").Should().Equal(a.Material);
        changes.GetProperty("materials").GetProperty("upserts")[0].GetProperty("kind").GetString().Should().Be("product");

        // Field users of North or company-wide; a PIN as a verifier keyed by this tablet, never the hash.
        Ids(changes, "users").Should().BeEquivalentTo([a.Operator, a.Roaming]);
        var users = changes.GetProperty("users").GetProperty("upserts").EnumerateArray().ToList();
        var pin = users.Single(u => u.GetProperty("id").GetGuid() == a.Operator).GetProperty("pin");
        users.Single(u => u.GetProperty("id").GetGuid() == a.Roaming).GetProperty("pin").ValueKind.Should().Be(JsonValueKind.Null);
        var salt = Convert.FromBase64String(pin.GetProperty("salt").GetString()!);
        var hash = Convert.FromBase64String(SyncHost.PinHash(salt).Split('$')[3]);
        pin.GetProperty("iterations").GetInt32().Should().Be(1000);
        pin.GetProperty("verifier").GetString().Should().Be(Convert.ToBase64String(HMACSHA256.HashData(Convert.FromBase64String(tablet.PinKey), hash)));
        set.GetRawText().Should().NotContain("pbkdf2").And.NotContain(host.B.Excavator.ToString());
    }

    [Fact]
    [Trait("Story", "US-P1-IAM-03")]
    [Trait("TestCase", "TC-P1-IAM-004")]
    public async Task A_delta_brings_what_changed_since_the_cursor_and_removes_what_left_the_tablet_s_scope()
    {
        var a = await host.CompanyAsync("sync-c");
        await host.AgeAsync(a, TimeSpan.FromHours(1)); // so only what this test changes falls in the delta
        using var tablet = await host.TabletAsync(a);
        var cursor = (await PullAsync(tablet)).GetProperty("cursor").GetString()!;
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        var admin = host.Admin(a);

        await Ok(host.SendAsync(HttpMethod.Post, $"/api/v1/assets/{a.Excavator}/move", admin, new { siteId = a.South }));
        await Ok(host.SendAsync(HttpMethod.Post, $"/api/v1/assets/{a.Truck}/move", admin, new { siteId = a.North }));
        await Ok(host.SendAsync(HttpMethod.Post, $"/api/v1/materials/{a.Material}/archive", admin));
        await Ok(host.SendAsync(HttpMethod.Post, $"/api/v1/identity/users/{a.Operator}/deactivate", admin));
        await Ok(host.SendAsync(HttpMethod.Put, $"/api/v1/identity/users/{a.Roaming}/pin", admin, new { pin = "502719" }));
        await Ok(host.SendAsync(HttpMethod.Delete, $"/api/v1/organization/sites/{a.North}/shift-patterns/2099-01-01", admin));
        // Another company's changes in the same minutes never reach this tablet, not even as removes.
        await Ok(host.SendAsync(HttpMethod.Post, $"/api/v1/assets/{host.B.Excavator}/move", host.Admin(host.B), new { siteId = host.B.South }));

        var set = await PullAsync(tablet, cursor);

        set.GetProperty("full").GetBoolean().Should().BeFalse();
        var changes = set.GetProperty("changes");
        Removes(changes, "assets").Should().Contain(a.Excavator).And.NotContain(host.B.Excavator);
        Ids(changes, "assets").Should().Equal(a.Truck);
        Ids(changes, "meters").Should().BeEmpty();
        Ids(changes, "materials").Should().BeEmpty();
        Removes(changes, "users").Should().Equal(a.Operator);
        Ids(changes, "users").Should().Equal(a.Roaming);
        Removes(changes, "meters").Should().Equal(a.Meter);
        Removes(changes, "materials").Should().Equal(a.Material);
        var roaming = changes.GetProperty("users").GetProperty("upserts").EnumerateArray().Single(u => u.GetProperty("id").GetGuid() == a.Roaming);
        roaming.GetProperty("pin").GetProperty("verifier").GetString().Should().NotBeNullOrEmpty();
        changes.GetProperty("shiftPatterns").GetProperty("upserts").GetArrayLength().Should().Be(0);
        changes.GetProperty("shiftPatterns").GetProperty("replace").GetBoolean().Should().BeTrue();
        set.GetRawText().Should().NotContain(host.B.Excavator.ToString());
    }

    [Fact]
    public async Task A_delta_starts_five_minutes_before_the_cursor_so_a_late_commit_is_not_missed()
    {
        var a = host.A;
        using var tablet = await host.TabletAsync(a);
        var cursor = (await PullAsync(tablet)).GetProperty("cursor").GetString()!;
        var at = DateTimeOffset.Parse(cursor, CultureInfo.InvariantCulture);
        await host.ExecuteAsync("UPDATE assets.assets SET changed_at = $1 WHERE id = $2", at.AddMinutes(-4), a.Loader);
        await host.ExecuteAsync("UPDATE assets.assets SET name = 'Hors fenêtre', changed_at = $1 WHERE id = $2", at.AddMinutes(-6), a.Truck);

        var changes = (await PullAsync(tablet, cursor)).GetProperty("changes");

        Ids(changes, "assets").Should().Contain(a.Loader);
        Ids(changes, "assets").Concat(Removes(changes, "assets")).Should().NotContain(a.Truck);
    }

    [Fact]
    public async Task A_cursor_the_server_did_not_give_is_refused_and_an_old_one_asks_for_a_snapshot()
    {
        using var tablet = await host.TabletAsync(host.A);
        var now = host.Clock.GetUtcNow().UtcDateTime;

        await ExpectProblemAsync(await tablet.SendAsync(HttpMethod.Get, $"{Changes}?cursor=yesterday"), HttpStatusCode.BadRequest, "sync.cursor_invalid");
        await ExpectProblemAsync(await tablet.SendAsync(HttpMethod.Get, $"{Changes}?cursor={Cursor(now.AddHours(1))}"), HttpStatusCode.BadRequest, "sync.cursor_invalid");
        await ExpectProblemAsync(await tablet.SendAsync(HttpMethod.Get, $"{Changes}?cursor={Cursor(now.AddDays(-8))}"), HttpStatusCode.UnprocessableEntity, "sync.cursor_expired");
        (await tablet.SendAsync(HttpMethod.Get, $"{Changes}?cursor={Cursor(now.AddDays(-6))}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Only_an_active_enrolled_tablet_pulls()
    {
        using var tablet = await host.TabletAsync(host.A);
        (await host.SendAsync(HttpMethod.Get, Changes, host.Admin(host.A))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        await Ok(host.SendAsync(HttpMethod.Post, $"{TestTablet.Devices}/{tablet.Id}/revoke", host.Admin(host.A)));

        await ExpectProblemAsync(await tablet.SendAsync(HttpMethod.Get, Changes), HttpStatusCode.Unauthorized, "devices.revoked");
    }

    [Fact]
    public async Task Each_company_s_tablet_gets_its_own_company_s_data()
    {
        using var tablet = await host.TabletAsync(host.B);

        var changes = (await PullAsync(tablet)).GetProperty("changes");

        Ids(changes, "sites").Should().Equal(host.B.North);
        Ids(changes, "materials").Should().Equal(host.B.Material);
        Ids(changes, "assets").Should().NotContain([host.A.Excavator, host.A.Loader, host.A.Truck]);
    }

    private static string Cursor(DateTime at) => at.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    private static async Task<JsonElement> PullAsync(TestTablet tablet, string? cursor = null)
    {
        var response = await tablet.SendAsync(HttpMethod.Get, cursor is null ? Changes : $"{Changes}?cursor={Uri.EscapeDataString(cursor)}");
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static IEnumerable<Guid> Ids(JsonElement changes, string collection) =>
        changes.GetProperty(collection).GetProperty("upserts").EnumerateArray().Select(r => r.GetProperty("id").GetGuid());

    private static IEnumerable<Guid> Removes(JsonElement changes, string collection) =>
        changes.GetProperty(collection).GetProperty("removes").EnumerateArray().Select(r => r.GetGuid());

    private static async Task Ok(Task<HttpResponseMessage> call)
    {
        var response = await call;
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private static async Task ExpectProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(status, body);
        JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().Should().Be(code);
    }
}
