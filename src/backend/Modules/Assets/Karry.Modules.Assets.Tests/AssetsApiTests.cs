using System.Net;
using System.Text.Json;
using Karry.Testing;
using Npgsql;
using static Karry.Modules.Assets.Tests.AssetsCalls;
using static Karry.Modules.Assets.Tests.AssetsRecords;

namespace Karry.Modules.Assets.Tests;

/// <summary>
/// The register over HTTP (US-P1-AST-01, US-P1-AST-02): assets registered, changed, moved and disposed, each change in
/// the company's ledger; an append-only site history; search and filters; a site role reaches only its sites; the asset
/// limit follows the soft-limit rules.
/// </summary>
[Trait("Story", "US-P1-AST-02")]
public sealed class AssetsApiTests(AssetsHost host) : IClassFixture<AssetsHost>
{
    [Fact]
    public async Task The_type_catalogue_lists_the_seeded_types_with_their_default_meters()
    {
        var tenant = await host.ProvisionAsync();

        var types = await Items(await host.AdminAsync(tenant, ApiCall.Get("/api/v1/assets/types")));

        types.Select(t => t.GetProperty("code").GetString()).Should().HaveCount(17).And.Contain(["excavator", "crusher-vsi", "fuel-bowser", "other"]);
        var truck = types.Single(t => t.GetProperty("code").GetString() == "haul-truck");
        truck.GetProperty("defaultMeters").EnumerateArray().Select(m => m.GetString()).Should().Equal("hours", "km");
        truck.GetProperty("components").EnumerateArray().Select(c => c.GetString()).Should().Contain("tyres");
        types.Single(t => t.GetProperty("code").GetString() == "other").GetProperty("defaultMeters").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task An_administrator_registers_an_asset_normalized_on_its_site_and_in_the_ledger_and_its_code_stays_taken()
    {
        var tenant = await host.ProvisionAsync();
        var site = await host.SiteAsync(tenant, "nord");

        var created = await host.AdminAsync(tenant, ApiCall.Post("/api/v1/assets", Machine("pel-01", site) with { Plate = " 123  tu 4567 " }));

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var asset = await Json(created);
        asset.GetProperty("code").GetString().Should().Be("PEL-01");
        asset.GetProperty("plate").GetString().Should().Be("123 TU 4567");
        asset.GetProperty("serialNumber").GetString().Should().Be("CAT0336-XE12");
        asset.GetProperty("status").GetString().Should().Be("active");
        asset.GetProperty("siteId").GetGuid().Should().Be(site);
        asset.GetProperty("sites").EnumerateArray().Single().GetProperty("siteId").GetGuid().Should().Be(site);
        (await host.LedgerCountAsync(tenant, "assets.asset_registered.v1")).Should().Be(1);

        var again = await host.AdminAsync(tenant, ApiCall.Post("/api/v1/assets", Machine("PEL-01", site)));
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(again)).GetProperty("code").GetString().Should().Be("assets.asset_code_taken");
    }

    [Theory]
    [InlineData("type", "crane", "assets.type_invalid")]
    [InlineData("year", 1949, "assets.year_invalid")]
    [InlineData("acquiredOn", "2999-01-01", "assets.acquired_on_invalid")]
    [InlineData("code", "-x", "assets.code_invalid")]
    public async Task Invalid_details_are_refused_with_their_error(string field, object value, string error)
    {
        var tenant = await host.ProvisionAsync();
        var site = await host.SiteAsync(tenant, "nord");
        var input = JsonSerializer.SerializeToNode(Machine("PEL-01", site), JsonSerializerOptions.Web)!.AsObject();
        input[field] = JsonSerializer.SerializeToNode(value);

        var response = await host.AdminAsync(tenant, ApiCall.Post("/api/v1/assets", input));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(response)).GetProperty("code").GetString().Should().Be(error);
        (await host.LedgerCountAsync(tenant, "assets.asset_registered.v1")).Should().Be(0);
    }

    [Fact]
    public async Task An_asset_on_an_archived_or_unknown_site_is_refused()
    {
        var tenant = await host.ProvisionAsync();
        var site = await host.SiteAsync(tenant, "old");
        (await host.AdminAsync(tenant, ApiCall.Post($"/api/v1/organization/sites/{site}/archive"))).StatusCode.Should().Be(HttpStatusCode.OK);

        foreach (var siteId in new[] { site, Guid.NewGuid() })
        {
            var response = await host.AdminAsync(tenant, ApiCall.Post("/api/v1/assets", Machine("PEL-01", siteId)));
            (await Json(response)).GetProperty("code").GetString().Should().Be("assets.site_invalid");
        }
    }

    [Fact]
    public async Task A_change_is_ledgered_once_and_a_disposed_asset_keeps_its_details_until_it_is_back()
    {
        var tenant = await host.ProvisionAsync();
        var site = await host.SiteAsync(tenant, "nord");
        var id = await host.RegisterAsync(tenant, Machine("PEL-01", site));
        var change = new { name = "Pelle 336", type = "excavator", make = "Caterpillar", model = "336 GC", serialNumber = "CAT0336-XE12", plate = (string?)null, year = 2021, acquiredOn = "2021-03-15" };

        var changed = await host.AdminAsync(tenant, ApiCall.Put($"/api/v1/assets/{id}", change));
        (await Json(changed)).GetProperty("model").GetString().Should().Be("336 GC");
        await host.AdminAsync(tenant, ApiCall.Put($"/api/v1/assets/{id}", change));
        (await host.LedgerCountAsync(tenant, "assets.asset_changed.v1")).Should().Be(1, "the same details again change nothing");

        var disposed = await host.AdminAsync(tenant, ApiCall.Post($"/api/v1/assets/{id}/status", new { status = "disposed" }));
        (await Json(disposed)).GetProperty("disposedAt").ValueKind.Should().Be(JsonValueKind.String);
        var refused = await host.AdminAsync(tenant, ApiCall.Put($"/api/v1/assets/{id}", change));
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(refused)).GetProperty("code").GetString().Should().Be("assets.asset_disposed");

        var back = await host.AdminAsync(tenant, ApiCall.Post($"/api/v1/assets/{id}/status", new { status = "idle" }));
        (await Json(back)).GetProperty("disposedAt").ValueKind.Should().Be(JsonValueKind.Null);
        (await host.LedgerCountAsync(tenant, "assets.asset_status_changed.v1")).Should().Be(2);
        (await host.AdminAsync(tenant, ApiCall.Post($"/api/v1/assets/{id}/status", new { status = "broken" }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-012")]
    public async Task A_machine_s_fuel_tank_is_set_cleared_and_ledgered_once_per_change()
    {
        var tenant = await host.ProvisionAsync();
        var site = await host.SiteAsync(tenant, "nord");
        var id = await host.RegisterAsync(tenant, Machine("PEL-01", site));
        string Url() => $"/api/v1/assets/{id}/fuel-tank";

        (await Json(await host.AdminAsync(tenant, ApiCall.Get($"/api/v1/assets/{id}")))).GetProperty("fuelTankLitres").ValueKind.Should().Be(JsonValueKind.Null);
        (await Json(await host.AdminAsync(tenant, ApiCall.Put(Url(), new { capacityLitres = 450.5m })))).GetProperty("fuelTankLitres").GetDecimal().Should().Be(450.5m);
        await host.AdminAsync(tenant, ApiCall.Put(Url(), new { capacityLitres = 450.5m }));
        (await host.LedgerCountAsync(tenant, "assets.asset_fuel_tank_changed.v1")).Should().Be(1, "the same capacity again changes nothing");

        foreach (var bad in new[] { 0m, -1m, 10_000.1m, 450.55m })
        {
            (await host.AdminAsync(tenant, ApiCall.Put(Url(), new { capacityLitres = bad }))).StatusCode.Should().Be(HttpStatusCode.BadRequest, $"{bad} L");
        }

        (await Json(await host.AdminAsync(tenant, ApiCall.Put(Url(), new { capacityLitres = (decimal?)null })))).GetProperty("fuelTankLitres").ValueKind.Should().Be(JsonValueKind.Null);
        await host.AdminAsync(tenant, ApiCall.Post($"/api/v1/assets/{id}/status", new { status = "disposed" }));
        (await host.AdminAsync(tenant, ApiCall.Put(Url(), new { capacityLitres = 100m }))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await host.LedgerCountAsync(tenant, "assets.asset_fuel_tank_changed.v1")).Should().Be(2);
    }

    [Fact]
    public async Task A_move_adds_an_arrival_to_the_site_history_which_the_database_never_lets_change()
    {
        var tenant = await host.ProvisionAsync();
        var nord = await host.SiteAsync(tenant, "nord");
        var sud = await host.SiteAsync(tenant, "sud");
        var id = await host.RegisterAsync(tenant, Machine("PEL-01", nord));

        var moved = await Json(await host.AdminAsync(tenant, ApiCall.Post($"/api/v1/assets/{id}/move", new { siteId = sud })));
        await host.AdminAsync(tenant, ApiCall.Post($"/api/v1/assets/{id}/move", new { siteId = sud }));

        moved.GetProperty("siteId").GetGuid().Should().Be(sud);
        moved.GetProperty("sites").EnumerateArray().Select(s => s.GetProperty("siteId").GetGuid()).Should().Equal(nord, sud);
        (await host.LedgerCountAsync(tenant, "assets.asset_moved.v1")).Should().Be(1, "moving to the site it is on changes nothing");

        // TC-P1-AST-002 (site history): the application role cannot rewrite where an asset was.
        foreach (var sql in new[]
        {
            $"UPDATE assets.site_assignments SET site_id = '{nord}' WHERE asset_id = '{id}'",
            $"DELETE FROM assets.site_assignments WHERE asset_id = '{id}'",
        })
        {
            var act = () => InTenantAsync(host.Database.App, tenant, sql);
            (await act.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        }

        // Even the owner (migrations) hits the trigger.
        var owner = () => InTenantAsync(host.Database.Owner, tenant, $"DELETE FROM assets.site_assignments WHERE asset_id = '{id}'");
        (await owner.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Contain("append-only");
    }

    [Fact]
    public async Task Search_matches_fragments_and_filters_by_site_type_and_status_page_by_page()
    {
        var tenant = await host.ProvisionAsync();
        var nord = await host.SiteAsync(tenant, "nord");
        var sud = await host.SiteAsync(tenant, "sud");
        await host.RegisterAsync(tenant, Machine("PEL-01", nord) with { Plate = "123 TU 4567" });
        await host.RegisterAsync(tenant, Machine("PEL-02", sud) with { Make = "Volvo", Model = "EC480" });
        await host.RegisterAsync(tenant, Machine("DUM-01", nord) with { Type = "haul-truck", Make = "Komatsu", Model = "HD785" });
        var disposed = await host.RegisterAsync(tenant, Machine("DUM-02", nord) with { Type = "haul-truck" });
        await host.AdminAsync(tenant, ApiCall.Post($"/api/v1/assets/{disposed}/status", new { status = "disposed" }));

        (await Codes(tenant, "")).Should().Equal("DUM-01", "PEL-01", "PEL-02");
        (await Codes(tenant, "?q=tu 45")).Should().Equal("PEL-01");
        (await Codes(tenant, "?q=ec4")).Should().Equal("PEL-02");
        (await Codes(tenant, "?q=komatsu")).Should().Equal("DUM-01");
        (await Codes(tenant, "?q=pel-")).Should().Equal("PEL-01", "PEL-02");
        (await Codes(tenant, "?q=%25")).Should().BeEmpty("% is a character to find, not a wildcard");
        (await Codes(tenant, $"?siteId={nord}")).Should().Equal("DUM-01", "PEL-01");
        (await Codes(tenant, "?type=haul-truck")).Should().Equal("DUM-01");
        (await Codes(tenant, "?status=disposed")).Should().Equal("DUM-02");

        var first = await Json(await host.AdminAsync(tenant, ApiCall.Get("/api/v1/assets?limit=2")));
        first.GetProperty("items").GetArrayLength().Should().Be(2);
        var cursor = first.GetProperty("nextCursor").GetString();
        var second = await Json(await host.AdminAsync(tenant, ApiCall.Get($"/api/v1/assets?limit=2&cursor={cursor}")));
        second.GetProperty("items").EnumerateArray().Select(a => a.GetProperty("code").GetString()).Should().Equal("PEL-02");
        second.GetProperty("nextCursor").ValueKind.Should().Be(JsonValueKind.Null);

        foreach (var (query, error) in new[] { ("?limit=201", "assets.limit_invalid"), ("?type=crane", "assets.type_invalid"), ("?status=lost", "assets.status_invalid") })
        {
            (await Json(await host.AdminAsync(tenant, ApiCall.Get($"/api/v1/assets{query}")))).GetProperty("code").GetString().Should().Be(error);
        }
    }

    [Fact]
    public async Task A_site_manager_reaches_only_the_assets_on_their_site_and_an_operator_registers_none()
    {
        var tenant = await host.ProvisionAsync();
        var nord = await host.SiteAsync(tenant, "nord");
        var sud = await host.SiteAsync(tenant, "sud");
        var onNord = await host.RegisterAsync(tenant, Machine("PEL-01", nord));
        var onSud = await host.RegisterAsync(tenant, Machine("PEL-02", sud));
        host.SiteOf[AssetsHost.SiteManager] = nord;
        host.SiteOf[AssetsHost.Operator] = nord;
        var manager = TestTokens.ForTenant(tenant, AssetsHost.SiteManager);

        (await Codes(tenant, "", manager)).Should().Equal("PEL-01");
        (await Codes(tenant, "", TestTokens.ForTenant(tenant, AssetsHost.Executive))).Should().Equal("PEL-01", "PEL-02");
        (await host.SendAsync(ApiCall.Get($"/api/v1/assets/{onSud}") with { Token = manager })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await host.SendAsync(ApiCall.Post($"/api/v1/assets/{onSud}/status", new { status = "idle" }) with { Token = manager })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Json(await host.SendAsync(ApiCall.Post("/api/v1/assets", Machine("PEL-03", sud)) with { Token = manager }))).GetProperty("code").GetString().Should().Be("assets.site_invalid");
        (await Json(await host.SendAsync(ApiCall.Post($"/api/v1/assets/{onNord}/move", new { siteId = sud }) with { Token = manager }))).GetProperty("code").GetString()
            .Should().Be("assets.site_invalid", "moving needs the destination site too");
        (await host.SendAsync(ApiCall.Post("/api/v1/assets", Machine("PEL-03", nord)) with { Token = manager })).StatusCode.Should().Be(HttpStatusCode.Created);

        var @operator = TestTokens.ForTenant(tenant, AssetsHost.Operator);
        (await Codes(tenant, "", @operator)).Should().Equal("PEL-01", "PEL-03");
        (await host.SendAsync(ApiCall.Post("/api/v1/assets", Machine("PEL-04", nord)) with { Token = @operator })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await host.SendAsync(ApiCall.Post($"/api/v1/assets/{onNord}/status", new { status = "idle" }) with { Token = @operator })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_asset_limit_counts_assets_not_disposed_with_the_soft_limit_grace()
    {
        var tenant = await host.ProvisionAsync();
        var site = await host.SiteAsync(tenant, "nord");
        host.Limits.ByTenant[tenant] = 1;

        await host.RegisterAsync(tenant, Machine("PEL-01", site));
        var second = await host.RegisterAsync(tenant, Machine("PEL-02", site));
        var third = await host.AdminAsync(tenant, ApiCall.Post("/api/v1/assets", Machine("PEL-03", site)));
        third.StatusCode.Should().Be(HttpStatusCode.Forbidden, "a limit of 1 lets one more in (grace), not two");
        (await Json(third)).GetProperty("code").GetString().Should().Be("billing.limit_reached");

        await host.AdminAsync(tenant, ApiCall.Post($"/api/v1/assets/{second}/status", new { status = "disposed" }));
        (await host.UsageAsync(tenant)).Should().Be(1);
        var replacement = await host.RegisterAsync(tenant, Machine("PEL-03", site));
        (await host.AdminAsync(tenant, ApiCall.Post($"/api/v1/assets/{second}/status", new { status = "active" }))).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "bringing a disposed asset back counts it again");
        await host.AdminAsync(tenant, ApiCall.Post($"/api/v1/assets/{replacement}/status", new { status = "in-repair" }));
        (await host.UsageAsync(tenant)).Should().Be(2, "an asset in repair still counts");
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task A_change_made_from_an_old_version_is_refused_and_the_newer_change_is_kept()
    {
        // Hardening plan H-C1: two people opened the same machine; the second to save must not overwrite the first.
        var tenant = await host.ProvisionAsync();
        var id = await host.RegisterAsync(tenant, Machine("PEL-01", await host.SiteAsync(tenant, "nord")));
        var opened = await host.AdminAsync(tenant, ApiCall.Get($"/api/v1/assets/{id}"));
        var version = opened.Headers.ETag!.Tag;
        (await Json(opened)).GetProperty("version").GetString().Should().Be(version, "body and header carry the same version");

        var first = await host.AdminAsync(tenant, ApiCall.Put($"/api/v1/assets/{id}", Change("336 GC")) with { IfMatch = version });
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        first.Headers.ETag!.Tag.Should().NotBe(version, "every saved change makes a new version");

        var second = await host.AdminAsync(tenant, ApiCall.Put($"/api/v1/assets/{id}", Change("336 NEXT")) with { IfMatch = version });
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(second)).GetProperty("code").GetString().Should().Be("request.version_conflict");

        (await Json(await host.AdminAsync(tenant, ApiCall.Get($"/api/v1/assets/{id}")))).GetProperty("model").GetString().Should().Be("336 GC");
        (await host.LedgerCountAsync(tenant, "assets.asset_changed.v1")).Should().Be(1, "the refused change left no trace");

        var retried = await host.AdminAsync(tenant, ApiCall.Put($"/api/v1/assets/{id}", Change("336 NEXT")) with { IfMatch = first.Headers.ETag.Tag });
        retried.StatusCode.Should().Be(HttpStatusCode.OK, "from the current version, the same change goes through");
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task Of_many_saves_from_one_version_at_the_same_moment_exactly_one_is_applied()
    {
        // The race between loading and saving: the check in the UPDATE (xmin), not only the comparison in the service.
        var tenant = await host.ProvisionAsync();
        var id = await host.RegisterAsync(tenant, Machine("PEL-01", await host.SiteAsync(tenant, "nord")));
        var version = (await Json(await host.AdminAsync(tenant, ApiCall.Get($"/api/v1/assets/{id}")))).GetProperty("version").GetString()!;

        var saves = await Task.WhenAll(Enumerable.Range(1, 8).Select(n =>
            host.AdminAsync(tenant, ApiCall.Put($"/api/v1/assets/{id}", Change($"336-{n}")) with { IfMatch = version })));

        saves.Count(s => s.StatusCode == HttpStatusCode.OK).Should().Be(1);
        saves.Count(s => s.StatusCode == HttpStatusCode.Conflict).Should().Be(7, "every other save is a version conflict, never a 500");
        (await host.LedgerCountAsync(tenant, "assets.asset_changed.v1")).Should().Be(1);
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task Status_changes_and_moves_at_the_same_moment_answer_200_only_for_what_was_saved()
    {
        // No If-Match on these, but two loads of the same version still race: the loser must hear 409, not 200 for a
        // change that was never saved (the service used to ignore the failed save). Every request below changes the
        // asset it loaded, so each 200 is one saved version, and each saved version is one ledger entry.
        var tenant = await host.ProvisionAsync();
        var sud = await host.SiteAsync(tenant, "sud");
        var id = await host.RegisterAsync(tenant, Machine("PEL-01", await host.SiteAsync(tenant, "nord")));
        var registered = (await Json(await host.AdminAsync(tenant, ApiCall.Get($"/api/v1/assets/{id}")))).GetProperty("version").GetString();

        var calls = await Task.WhenAll(Enumerable.Range(0, 8).Select(n => n switch
        {
            0 => host.AdminAsync(tenant, ApiCall.Post($"/api/v1/assets/{id}/move", new { siteId = sud })),
            _ => host.AdminAsync(tenant, ApiCall.Post($"/api/v1/assets/{id}/status", new { status = n % 2 == 0 ? "idle" : "in-repair" })),
        }));

        calls.Should().OnlyContain(c => c.StatusCode == HttpStatusCode.OK || c.StatusCode == HttpStatusCode.Conflict);
        var versions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var call in calls.Where(c => c.StatusCode == HttpStatusCode.OK))
        {
            versions.Add((await Json(call)).GetProperty("version").GetString()!);
        }

        versions.Should().NotContain(registered, "a 200 always reports a saved change");
        var ledgered = await host.LedgerCountAsync(tenant, "assets.asset_status_changed.v1") + await host.LedgerCountAsync(tenant, "assets.asset_moved.v1");
        ledgered.Should().Be(versions.Count, "every version answered was saved and ledgered, and nothing else was");
    }

    [Theory]
    [Trait("Story", "P1.18a")]
    [InlineData("4711")]
    [InlineData("\"abc\"")]
    [InlineData("\"1\", \"2\"")]
    public async Task A_malformed_if_match_is_refused_and_nothing_changes(string ifMatch)
    {
        var tenant = await host.ProvisionAsync();
        var id = await host.RegisterAsync(tenant, Machine("PEL-01", await host.SiteAsync(tenant, "nord")));

        var response = await host.AdminAsync(tenant, ApiCall.Put($"/api/v1/assets/{id}", Change("336 GC")) with { IfMatch = ifMatch });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(response)).GetProperty("code").GetString().Should().Be("request.if_match_invalid");
        (await Json(await host.AdminAsync(tenant, ApiCall.Get($"/api/v1/assets/{id}")))).GetProperty("model").GetString().Should().Be("336");
    }

    private static object Change(string model) =>
        new { name = "Pelle 336", type = "excavator", make = "Caterpillar", model, serialNumber = (string?)null, plate = (string?)null, year = 2021, acquiredOn = "2021-03-15" };

    private async Task<IReadOnlyList<string?>> Codes(Guid tenant, string query, string? token = null) =>
        [.. (await Items(await host.SendAsync(ApiCall.Get($"/api/v1/assets{query}") with { Token = token ?? Admin(tenant) }))).Select(a => a.GetProperty("code").GetString())];
}
