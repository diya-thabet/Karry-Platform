using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Integrity.Domain;
using Karry.Testing;
using Npgsql;
using static Karry.Modules.Integrity.Tests.IntegrityCalls;

namespace Karry.Modules.Integrity.Tests;

/// <summary>
/// A company's rule settings (ADR-0036 §1, US-P2-INT-01 AC3) over HTTP on real PostgreSQL: read by those who read
/// flags, changed by a company administrator who just signed in, never for a security rule's switch; every change is
/// ledgered; the rules then run with them, and another company keeps its own.
/// </summary>
[Trait("Story", "US-P2-INT-01")]
public sealed class RuleSettingsApiTests(IntegrityHost host) : IClassFixture<IntegrityHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_company_without_settings_runs_every_rule_of_the_catalogue_with_its_defaults()
    {
        var tenant = await host.ProvisionAsync();

        var rules = await host.RulesAsync(tenant);

        rules.Select(r => r.GetProperty("rule").GetString()).Should().Equal(
            "RULE-FO-01", "RULE-FO-02", "RULE-FO-03", "RULE-FO-04", "RULE-FO-05", "RULE-FO-06", "RULE-FO-07", "RULE-FO-08", "RULE-FO-09", "RULE-FO-10", "RULE-FO-11", "RULE-WB-01", "RULE-WB-02", "RULE-WB-03", "RULE-WB-04", "RULE-WB-05", "RULE-WB-06", "RULE-WB-07", "RULE-WB-09", "RULE-FUEL-01", "RULE-FUEL-02", "RULE-FUEL-03", "RULE-FUEL-06", "RULE-FUEL-07", "RULE-FUEL-08", "RULE-FUEL-04", "RULE-FUEL-05");
        rules.Should().OnlyContain(r => r.GetProperty("enabled").GetBoolean() && r.GetProperty("version").GetString() == "\"0\"");
        rules.Where(r => r.GetProperty("security").GetBoolean()).Select(r => r.GetProperty("rule").GetString()).Should().Equal("RULE-FO-05", "RULE-FO-06", "RULE-FO-07", "RULE-FO-09", "RULE-FO-10", "RULE-FO-11", "RULE-WB-05");
        var margin = Rule(rules, "RULE-FO-04").GetProperty("thresholds")[0];
        (margin.GetProperty("name").GetString(), margin.GetProperty("value").GetDecimal(), margin.GetProperty("unit").GetString(), margin.GetProperty("max").GetDecimal())
            .Should().Be(("marginMetres", 200m, "m", 5000m));
    }

    [Fact]
    public async Task A_changed_threshold_is_saved_ledgered_and_used_by_the_rule_and_a_stale_form_is_refused()
    {
        var tenant = await host.ProvisionAsync();

        using var saved = await host.PutAsync(Recent(tenant, "admin-1"), new("RULE-FO-04", new { enabled = true, thresholds = new { marginMetres = 500 } }, "\"0\""));
        saved.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await saved.Content.ReadFromJsonAsync<JsonElement>(Ct);
        body.GetProperty("thresholds")[0].GetProperty("value").GetDecimal().Should().Be(500m);
        saved.Headers.ETag!.Tag.Should().Be(body.GetProperty("version").GetString()).And.NotBe("\"0\"");
        body.GetProperty("changedBy").GetString().Should().Be("admin-1");

        using var stale = await host.PutAsync(Recent(tenant, "admin-1"), new("RULE-FO-04", new { enabled = false, thresholds = (object?)null }, "\"0\""));
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await host.SettingsAsync(tenant, IntegrityRules.Geofence)).Should().Be((true, 500m));
        (await host.ScalarAsync<long>($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'integrity.rule_settings_changed.v1'")).Should().Be(1);
    }

    [Fact]
    public async Task A_security_rule_cannot_be_switched_off_by_the_api_nor_in_the_database()
    {
        var tenant = await host.ProvisionAsync();

        using var refused = await host.PutAsync(Recent(tenant, "admin-1"), new("RULE-FO-07", new { enabled = false, thresholds = (object?)null }));
        (await ProblemCodeAsync(refused)).Should().Be("integrity.rule_locked");
        (await host.SettingsAsync(tenant, IntegrityRules.RevokedDevice)).Enabled.Should().BeTrue();

        foreach (var rule in RuleCatalog.All.Where(r => r.Security))
        {
            await FluentActions.Awaiting(() => host.ExecuteAsync(
                    $"INSERT INTO integrity.rule_settings (id, tenant_id, rule, enabled, thresholds, changed_at) VALUES ('{Guid.CreateVersion7()}', '{tenant}', '{rule.Code}', false, '{{}}', now())"))
                .Should().ThrowAsync<PostgresException>($"a check constraint keeps {rule.Code} on");
        }
    }

    [Fact]
    public async Task Unknown_rules_and_thresholds_out_of_range_are_refused()
    {
        var tenant = await host.ProvisionAsync();

        using var unknown = await host.PutAsync(Recent(tenant, "admin-1"), new("RULE-XX-99", new { enabled = true, thresholds = (object?)null }));
        using var range = await host.PutAsync(Recent(tenant, "admin-1"), new("RULE-FO-03", new { enabled = true, thresholds = new { maxSkewMinutes = 0 } }));
        using var name = await host.PutAsync(Recent(tenant, "admin-1"), new("RULE-FO-03", new { enabled = true, thresholds = new { marginMetres = 10 } }));
        using var decimals = await host.PutAsync(Recent(tenant, "admin-1"), new("RULE-FO-02", new { enabled = true, thresholds = new { toleranceHours = 0.25m } }));

        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ProblemCodeAsync(range)).Should().Be("integrity.threshold_invalid");
        (await ProblemCodeAsync(name)).Should().Be("integrity.threshold_unknown");
        (await ProblemCodeAsync(decimals)).Should().Be("integrity.threshold_invalid");
    }

    [Fact]
    public async Task A_switched_off_rule_raises_nothing_new_and_its_open_flags_stay_open()
    {
        var tenant = await host.ProvisionAsync();
        var (meter, site) = (new FlagSubject("meter", Guid.CreateVersion7()), Guid.CreateVersion7());
        await host.SyncAsync(tenant, Gap(meter, site, "a>b"));

        using var off = await host.PutAsync(Recent(tenant, "admin-1"), new("RULE-FO-01", new { enabled = false, thresholds = (object?)null }));
        off.StatusCode.Should().Be(HttpStatusCode.OK);
        await host.SyncAsync(tenant, Gap(meter, site, "c>d"));
        await host.SyncAsync(tenant, Gap(new FlagSubject("meter", Guid.CreateVersion7()), site, "e>f"));

        (await host.ScalarAsync<string>($"SELECT string_agg(key || ':' || (closed_at IS NULL), ',') FROM integrity.flags WHERE tenant_id = '{tenant}'"))
            .Should().Be("a>b:true");
    }

    [Fact]
    public async Task Changing_a_rule_needs_a_recent_sign_in_and_the_administrator_reading_needs_the_flags_permission()
    {
        var tenant = await host.ProvisionAsync();
        host.SiteOf[IntegrityHost.SiteManager] = Guid.CreateVersion7();
        var body = new { enabled = false, thresholds = (object?)null };

        using var longAgo = await host.PutAsync(TestTokens.ForTenant(tenant, "admin-1"), new("RULE-FO-01", body));
        using var manager = await host.PutAsync(Recent(tenant, IntegrityHost.SiteManager), new("RULE-FO-01", body));
        using var managerReads = await host.RulesPageAsync(TestTokens.ForTenant(tenant, IntegrityHost.SiteManager));
        using var field = await host.RulesPageAsync(TestTokens.ForTenant(tenant, IntegrityHost.Operator));

        longAgo.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a rule decides what gets flagged: step-up first");
        manager.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        managerReads.StatusCode.Should().Be(HttpStatusCode.OK);
        field.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await host.SettingsAsync(tenant, IntegrityRules.Continuity)).Enabled.Should().BeTrue();
    }

    [Fact]
    public async Task Another_company_keeps_its_own_settings()
    {
        var (tenant, other) = (await host.ProvisionAsync(), await host.ProvisionAsync());

        using var saved = await host.PutAsync(Recent(tenant, "admin-1"), new("RULE-FO-03", new { enabled = true, thresholds = new { maxSkewMinutes = 45 } }));
        saved.StatusCode.Should().Be(HttpStatusCode.OK);

        (await host.SettingsAsync(other, IntegrityRules.ClockSkew)).Should().Be((true, 10m));
        Rule(await host.RulesAsync(other), "RULE-FO-03").GetProperty("thresholds")[0].GetProperty("value").GetDecimal().Should().Be(10m);
        (await host.ScalarAsync<long>($"SELECT count(*) FROM integrity.rule_settings WHERE tenant_id = '{other}'")).Should().Be(0);
    }

    private static JsonElement Rule(IEnumerable<JsonElement> rules, string code) => rules.Single(r => r.GetProperty("rule").GetString() == code);

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();
    }

    /// <summary>A continuity gap on a meter.</summary>
    private static RuleFindings Gap(FlagSubject meter, Guid site, string key) =>
        new(meter, IntegrityRules.Continuity, site, [new Finding(key, [], [], new Dictionary<string, string>())]);
}
