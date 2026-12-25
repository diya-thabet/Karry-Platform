using System.Net;
using System.Text.Json;
using Karry.Modules.Integrity.Contracts;
using Karry.Testing;
using Npgsql;
using static Karry.Modules.Integrity.Tests.IntegrityCalls;

namespace Karry.Modules.Integrity.Tests;

/// <summary>
/// Integrity flags (ADR-0036 §2, §3): another module syncs what a rule finds about a subject, in its own transaction;
/// missing flags open, flags no longer found close, every change is ledgered, nothing is deleted; the portal reads the
/// flags of its sites, never another company's.
/// </summary>
[Trait("Story", "US-P2-INT-01")]
public sealed partial class FlagsTests(IntegrityHost host) : IClassFixture<IntegrityHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Finding Gap(string key, params Guid[] entries) =>
        new(key, [.. entries.Select(e => new FlagSubject("shift_entry", e))], ["sha256:" + new string('a', 64)], new Dictionary<string, string> { ["end"] = "100.0", ["start"] = "104.0" });

    [Fact]
    public async Task Findings_open_flags_once_and_a_finding_gone_closes_its_flag_with_the_reason()
    {
        var tenant = await host.ProvisionAsync();
        var (meter, site, a, b, c) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var subject = new FlagSubject("meter", meter);

        await host.SyncAsync(tenant, new(subject, IntegrityRules.Continuity, site, [Gap("a>b", a, b), Gap("b>c", b, c)]));
        await host.SyncAsync(tenant, new(subject, IntegrityRules.Continuity, site, [Gap("a>b", a, b), Gap("b>c", b, c)]));
        await host.SyncAsync(tenant, new(subject, IntegrityRules.Continuity, site, [Gap("b>c", b, c)]));
        await host.SyncAsync(tenant, new(subject, IntegrityRules.Continuity, site, [Gap("a>b", a, b), Gap("b>c", b, c)]));

        // Flags opened in the same millisecond have UUIDv7 IDs in no particular order: compare as a set.
        var all = await ListAsync(Admin(tenant), "?status=all");
        all.Select(f => $"{f.GetProperty("key").GetString()} {(f.GetProperty("closedAt").ValueKind == JsonValueKind.Null ? "open" : f.GetProperty("closeReason").GetString())}")
            .Should().BeEquivalentTo("a>b open", "b>c open", "a>b re-evaluated");
        var newest = all.Single(f => f.GetProperty("key").GetString() == "a>b" && f.GetProperty("closedAt").ValueKind == JsonValueKind.Null);
        (newest.GetProperty("rule").GetString(), newest.GetProperty("severity").GetString(), newest.GetProperty("subject").GetProperty("id").GetGuid()).Should().Be(("RULE-FO-01", "high", meter));
        newest.GetProperty("related").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).Should().Equal(a, b);
        newest.GetProperty("details").GetProperty("start").GetString().Should().Be("104.0");
        (await host.ScalarAsync<long>($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'integrity.flag_opened.v1'")).Should().Be(3);
        (await host.ScalarAsync<long>($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'integrity.flag_closed.v1'")).Should().Be(1);
    }

    [Fact]
    public async Task A_flag_only_closes_it_is_never_deleted_nor_changed_otherwise()
    {
        var tenant = await host.ProvisionAsync();
        await host.SyncAsync(tenant, new(new FlagSubject("meter", Guid.CreateVersion7()), IntegrityRules.Continuity, Guid.CreateVersion7(), [Gap("x", Guid.CreateVersion7())]));

        await FluentActions.Awaiting(() => host.ExecuteAsync($"DELETE FROM integrity.flags WHERE tenant_id = '{tenant}'")).Should().ThrowAsync<PostgresException>();
        await FluentActions.Awaiting(() => host.ExecuteAsync($"UPDATE integrity.flags SET severity = 'low' WHERE tenant_id = '{tenant}'")).Should().ThrowAsync<PostgresException>();
        await host.ExecuteAsync($"UPDATE integrity.flags SET closed_at = now(), close_reason = 'settled' WHERE tenant_id = '{tenant}'");
        await FluentActions.Awaiting(() => host.ExecuteAsync($"UPDATE integrity.flags SET close_reason = 'changed' WHERE tenant_id = '{tenant}'"))
            .Should().ThrowAsync<PostgresException>("a closed flag stays as it was closed");
    }

    [Fact]
    public async Task The_list_pages_newest_first_filters_and_rejects_what_it_does_not_know()
    {
        var tenant = await host.ProvisionAsync();
        var site = Guid.CreateVersion7();
        for (var i = 0; i < 3; i++)
        {
            await host.SyncAsync(tenant, new(new FlagSubject("meter", Guid.CreateVersion7()), IntegrityRules.Continuity, site, [Gap($"k{i}", Guid.CreateVersion7())]));
        }

        var first = await (await host.FlagsAsync(Admin(tenant), "?limit=2")).JsonAsync(Ct);
        var cursor = first.GetProperty("nextCursor").GetGuid();
        var second = await (await host.FlagsAsync(Admin(tenant), $"?limit=2&cursor={cursor}")).JsonAsync(Ct);

        // Pages follow the IDs (UUIDv7: creation order across milliseconds): two pages hold the three flags once each.
        var pages = first.GetProperty("items").EnumerateArray().Concat(second.GetProperty("items").EnumerateArray()).Select(f => f.GetProperty("key").GetString()).ToList();
        first.GetProperty("items").GetArrayLength().Should().Be(2);
        pages.Should().BeEquivalentTo(["k0", "k1", "k2"]);
        second.GetProperty("nextCursor").ValueKind.Should().Be(JsonValueKind.Null);
        (await ListAsync(Admin(tenant), "?rule=RULE-FO-02")).Should().BeEmpty();
        (await host.FlagsAsync(Admin(tenant), "?rule=RULE-XX-99")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await host.FlagsAsync(Admin(tenant), "?status=solved")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await host.FlagsAsync(Admin(tenant), "?limit=0")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_site_role_reads_the_flags_of_its_sites_a_field_role_none_and_another_company_never()
    {
        var (tenant, other) = (await host.ProvisionAsync(), await host.ProvisionAsync());
        var (north, south) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await host.SyncAsync(tenant, new(new FlagSubject("meter", Guid.CreateVersion7()), IntegrityRules.Continuity, north, [Gap("north", Guid.CreateVersion7())]));
        await host.SyncAsync(tenant, new(new FlagSubject("meter", Guid.CreateVersion7()), IntegrityRules.Continuity, south, [Gap("south", Guid.CreateVersion7())]));
        host.SiteOf[IntegrityHost.SiteManager] = north;

        var manager = await ListAsync(TestTokens.ForTenant(tenant, IntegrityHost.SiteManager), "");
        var field = await host.FlagsAsync(TestTokens.ForTenant(tenant, IntegrityHost.Operator), "");
        var elsewhere = await ListAsync(Admin(other), "");

        manager.Select(f => f.GetProperty("key").GetString()).Should().Equal("north");
        field.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        elsewhere.Should().BeEmpty();
    }

    private async Task<List<JsonElement>> ListAsync(string token, string query)
    {
        using var response = await host.FlagsAsync(token, query);
        return await response.ItemsAsync();
    }
}
