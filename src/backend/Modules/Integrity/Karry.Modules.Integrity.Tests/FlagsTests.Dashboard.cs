using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Karry.Modules.Integrity.Contracts;
using static Karry.Modules.Integrity.Tests.IntegrityCalls;

namespace Karry.Modules.Integrity.Tests;

/// <summary>The integrity dashboard's flag numbers (US-P3-INT-01 AC1 and AC2, ADR-0048).</summary>
public sealed partial class FlagsTests
{
    private const string Dashboard = "/api/v1/integrity/dashboard";
    private const string Leaderboards = "/api/v1/integrity/leaderboard";

    [Fact]
    [Trait("Story", "US-P3-INT-01")]
    [Trait("TestCase", "TC-P3-INT-003")]
    public async Task The_dashboard_counts_are_what_the_flags_table_holds_for_the_sites_the_caller_sees()
    {
        var tenant = await host.ProvisionAsync();
        var (mine, theirs) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        host.SiteOf[IntegrityHost.SiteManager] = mine;
        foreach (var site in new[] { mine, mine, theirs })
        {
            await host.SyncAsync(tenant, Found(new FlagSubject("fuel_dispense", Guid.CreateVersion7()), site, IntegrityRules.FuelConsumption));
        }

        var resolved = new FlagSubject("fuel_dispense", Guid.CreateVersion7());
        await host.SyncAsync(tenant, Found(resolved, mine, IntegrityRules.FuelConsumption));
        await ResolveAsync(tenant, (await ListAsync(Admin(tenant), $"?subjectId={resolved.Id}")).Single(), "explained");
        await host.SyncAsync(tenant, new(new FlagSubject("meter", Guid.CreateVersion7()), IntegrityRules.Continuity, mine, [Gap("a>b", Guid.CreateVersion7())]));

        var company = await host.CaseAsync(new(tenant, HttpMethod.Get, Dashboard));
        var site1 = await host.CaseAsync(new(tenant, HttpMethod.Get, Dashboard) { Subject = IntegrityHost.SiteManager });
        var outside = await host.CaseAsync(new(tenant, HttpMethod.Get, $"{Dashboard}?siteId={theirs}") { Subject = IntegrityHost.SiteManager });
        var refused = await host.RefusedAsync(new(tenant, HttpMethod.Get, $"{Dashboard}?days=7"));

        var truth = await host.ScalarAsync<string>(
            $"SELECT string_agg(rule || ':' || n, ',' ORDER BY rule) FROM (SELECT rule, count(*) AS n FROM integrity.flags WHERE tenant_id = '{tenant}' AND closed_at IS NULL GROUP BY rule) t");
        Open(company).Should().Be(truth).And.Be("RULE-FO-01:1,RULE-FUEL-05:3");
        Open(site1).Should().Be("RULE-FO-01:1,RULE-FUEL-05:2");
        Open(outside).Should().BeEmpty("a site the caller does not see counts nothing");
        company.GetProperty("trend").EnumerateArray().Sum(d => d.GetProperty("opened").GetInt32()).Should().Be(5, "a resolved flag was still opened");
        company.GetProperty("open")[0].GetProperty("severity").GetString().Should().Be("high");
        refused.Should().Be((HttpStatusCode.BadRequest, "integrity.dashboard_days_invalid"));
    }

    [Fact]
    [Trait("Story", "US-P3-INT-01")]
    public async Task A_year_of_a_sites_flags_is_counted_in_under_two_seconds()
    {
        var tenant = await host.ProvisionAsync();
        var site = Guid.CreateVersion7();
        await host.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $$"""
            INSERT INTO integrity.flags (id, tenant_id, rule, severity, subject_type, subject_id, key, site_id, related, evidence, details, opened_at, closed_at, close_reason)
            SELECT gen_random_uuid(), '{{tenant}}', 'RULE-FUEL-05', 'high', 'fuel_dispense', gen_random_uuid(), 'consumption', '{{site}}', '[]', '[]', '{}', at,
                   CASE WHEN n % 20 <> 0 THEN at END, CASE WHEN n % 20 <> 0 THEN 're-evaluated' END
            FROM (SELECT n, now() - make_interval(hours => n % 8760) AS at FROM generate_series(1, 50000) AS n) AS year
            """));
        var watch = Stopwatch.StartNew();

        var report = await host.CaseAsync(new(tenant, HttpMethod.Get, $"{Dashboard}?days=90&siteId={site}"));

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2), "P3.12: twelve months of one site");
        report.GetProperty("open")[0].GetProperty("count").GetInt32().Should().Be(2500);
    }

    [Fact]
    [Trait("Story", "US-P3-INT-01")]
    [Trait("TestCase", "TC-P3-INT-002")]
    public async Task The_leaderboard_is_for_those_with_its_company_wide_permission_only()
    {
        var tenant = await host.ProvisionAsync();
        var (quiet, loud) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        host.SiteOf[IntegrityHost.SiteManager] = loud;
        foreach (var site in new[] { quiet, loud, loud })
        {
            await host.SyncAsync(tenant, Found(new FlagSubject("fuel_dispense", Guid.CreateVersion7()), site, IntegrityRules.FuelConsumption));
        }

        var manager = await host.RefusedAsync(new(tenant, HttpMethod.Get, Leaderboards) { Subject = IntegrityHost.SiteManager });
        var ranked = await host.CaseAsync(new(tenant, HttpMethod.Get, Leaderboards));

        manager.Status.Should().Be(HttpStatusCode.Forbidden, "a site manager reads their site's flags but ranks nobody");
        var sites = ranked.GetProperty("boards").EnumerateArray().Single(b => b.GetProperty("board").GetString() == "sites");
        sites.GetProperty("rows").EnumerateArray().Select(r => (r.GetProperty("key").GetGuid(), r.GetProperty("flagged").GetInt32()))
            .Should().Equal((loud, 2), (quiet, 1));
    }

    private static string Open(JsonElement report) => string.Join(
        ',', report.GetProperty("open").EnumerateArray().Select(t => $"{t.GetProperty("rule").GetString()}:{t.GetProperty("count").GetInt32()}"));
}
