using System.Net;
using Karry.Testing;
using Npgsql;
using static Karry.Modules.Flags.Tests.FlagsCalls;

namespace Karry.Modules.Flags.Tests;

/// <summary>
/// Flags over HTTP (US-P1-PLT-05, TC-P1-PLT-009): a change applies at once without a release, per company, per user
/// and platform-wide; company changes are in that company's ledger, platform-wide ones in the append-only history.
/// </summary>
[Trait("Story", "US-P1-PLT-05")]
public sealed class FlagsApiTests(FlagsHost host) : IClassFixture<FlagsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("TestCase", "TC-P1-PLT-009")]
    public async Task A_company_change_applies_at_once_only_to_that_company_and_is_in_its_ledger()
    {
        var a = await host.ProvisionAsync();
        var b = await host.ProvisionAsync();
        (await host.FlagAsync(a, "user-1")).Should().BeTrue("the declared default");

        (await host.SetAsync($"/api/v1/flags/tenants/{a}/{Banner}", new { enabled = false })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await host.SetAsync($"/api/v1/flags/tenants/{a}/{Banner}", new { enabled = false })).StatusCode.Should().Be(HttpStatusCode.OK, "repeating changes nothing");

        (await host.FlagAsync(a, "user-1")).Should().BeFalse("no release, no 60 s wait on this instance");
        (await host.FlagAsync(b, "user-1")).Should().BeTrue("another company is not affected");
        (await host.LedgerAsync(a)).Should().Be(1);
        (await host.LedgerAsync(b)).Should().Be(0);

        var overrides = await Json(await host.SendAsync(ApiCall.Get($"/api/v1/flags/tenants/{a}") with { Token = TestTokens.ForPlatformOperator() }));
        overrides.GetProperty("items").EnumerateArray().Single().GetProperty("enabled").GetBoolean().Should().BeFalse();

        (await host.SetAsync($"/api/v1/flags/tenants/{a}/{Banner}", new { enabled = (bool?)null })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await host.FlagAsync(a, "user-1")).Should().BeTrue("the override is removed");
        (await host.LedgerAsync(a)).Should().Be(2);
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task Many_operators_setting_a_company_s_flag_at_once_never_get_a_server_error()
    {
        // Hardening plan H-C1: the first override of a flag is a new row; set at the same moment by several operators,
        // each answer is the saved flag or a 409 (try again), never a 500, and the company has one override.
        var tenant = await host.ProvisionAsync();

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => host.SetAsync($"/api/v1/flags/tenants/{tenant}/{Banner}", new { enabled = i % 2 == 0 })));

        foreach (var answer in answers)
        {
            answer.StatusCode.Should().BeOneOf([HttpStatusCode.OK, HttpStatusCode.Conflict], await answer.Content.ReadAsStringAsync(Ct));
        }

        answers.Should().Contain(a => a.StatusCode == HttpStatusCode.OK);
        var overrides = await Json(await host.SendAsync(ApiCall.Get($"/api/v1/flags/tenants/{tenant}") with { Token = TestTokens.ForPlatformOperator() }));
        overrides.GetProperty("items").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task A_user_override_beats_the_company_s()
    {
        var tenant = await host.ProvisionAsync();
        await host.SetAsync($"/api/v1/flags/tenants/{tenant}/{Banner}", new { enabled = false });
        await host.SetAsync($"/api/v1/flags/tenants/{tenant}/{Banner}", new { enabled = true, userSubject = "pilot-user" });

        (await host.FlagAsync(tenant, "pilot-user")).Should().BeTrue();
        (await host.FlagAsync(tenant, "someone-else")).Should().BeFalse();
    }

    [Fact]
    [Trait("TestCase", "TC-P1-PLT-009")]
    public async Task A_platform_kill_switch_applies_everywhere_and_its_history_cannot_be_rewritten()
    {
        var tenant = await host.ProvisionAsync();
        var withOverride = await host.ProvisionAsync();
        await host.SetAsync($"/api/v1/flags/tenants/{withOverride}/{Banner}", new { enabled = true });

        try
        {
            (await host.SetAsync($"/api/v1/flags/{Banner}", new { enabled = false })).StatusCode.Should().Be(HttpStatusCode.OK);

            (await host.FlagAsync(tenant, "user-1")).Should().BeFalse("the platform value applies at once");
            (await host.FlagAsync(withOverride, "user-1")).Should().BeTrue("a company override is more specific");
            var catalog = await Json(await host.SendAsync(ApiCall.Get("/api/v1/flags/catalog") with { Token = TestTokens.ForPlatformOperator() }));
            catalog.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("key").GetString() == Banner).GetProperty("platform").GetBoolean().Should().BeFalse();
            (await ScalarAsync(host.Database.Admin, $"SELECT count(*) FROM flags.platform_flag_changes WHERE key = '{Banner}' AND after = false")).Should().BeGreaterThanOrEqualTo(1);

            var rewrite = async () => await ScalarAsync(host.Database.App, "UPDATE flags.platform_flag_changes SET after = true");
            await rewrite.Should().ThrowAsync<PostgresException>();
            var erase = async () => await ScalarAsync(host.Database.Owner, "DELETE FROM flags.platform_flag_changes");
            (await erase.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Contain("append-only");
        }
        finally
        {
            await host.SetAsync($"/api/v1/flags/{Banner}", new { enabled = (bool?)null });
        }

        (await host.FlagAsync(tenant, "user-1")).Should().BeTrue();
    }

    [Fact]
    public async Task Unknown_flags_and_companies_are_refused_and_only_operators_change_flags()
    {
        var tenant = await host.ProvisionAsync();

        var unknown = await host.SetAsync($"/api/v1/flags/tenants/{tenant}/portal.usage-baner", new { enabled = true });
        unknown.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(unknown)).GetProperty("code").GetString().Should().Be("flags.flag_unknown");
        var platformUser = await host.SetAsync($"/api/v1/flags/{Banner}", new { enabled = true, userSubject = "x" });
        (await Json(platformUser)).GetProperty("code").GetString().Should().Be("flags.subject_not_allowed");
        var missing = await host.SetAsync($"/api/v1/flags/tenants/{Guid.CreateVersion7()}/{Banner}", new { enabled = true });
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await host.SendAsync(ApiCall.Put($"/api/v1/flags/{Banner}", new { enabled = false }) with { Token = TestTokens.ForTenant(tenant) }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "a company user is not an operator");
        (await host.SendAsync(ApiCall.Get("/api/v1/flags") with { Token = TestTokens.ForPlatformOperator() })).StatusCode.Should().NotBe(HttpStatusCode.OK, "the caller's flags need a company");
    }
}
