using System.Globalization;
using System.Net;
using Karry.Modules.Organization.Application;
using Karry.Modules.Organization.Domain;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using static Karry.Modules.Organization.Tests.OrganizationCalls;

namespace Karry.Modules.Organization.Tests;

/// <summary>
/// Shift patterns, non-working days and instances over HTTP (US-P1-ORG-02): each change in the company's ledger and
/// applied at once to the stored instances of the next 30 days; history never rewritten; a site manager on their sites.
/// </summary>
[Trait("Story", "US-P1-ORG-02")]
public sealed class ShiftsApiTests(OrganizationHost host) : IClassFixture<OrganizationHost>
{
    private const string Zone = "Africa/Tunis";

    private static readonly string[] Week = ["mon", "tue", "wed", "thu", "fri", "sat", "sun"];

    private static readonly object TwoTwelves = new
    {
        shifts = new[]
        {
            new { code = "DAY", name = "Jour", start = "06:00", end = "18:00", days = Week },
            new { code = "NIGHT", name = "Nuit", start = "18:00", end = "06:00", days = Week },
        },
    };

    private static readonly object ThreeEights = new
    {
        shifts = new[]
        {
            new { code = "M", name = "Matin", start = "06:00", end = "14:00", days = Week },
            new { code = "A", name = "Après-midi", start = "14:00", end = "22:00", days = Week },
            new { code = "N", name = "Nuit", start = "22:00", end = "06:00", days = Week },
        },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly Today() => ShiftCalendar.Today(Zone, DateTimeOffset.UtcNow);

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task A_first_pattern_is_ledgered_and_stores_the_shifts_of_the_next_30_days_at_once()
    {
        var (tenant, token, site) = await SiteAsync();
        var from = Today().AddDays(-3);

        var set = await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{site}/shift-patterns/{Iso(from)}", TwoTwelves) with { Token = token });

        set.StatusCode.Should().Be(HttpStatusCode.OK, "the first pattern may start on any date");
        var pattern = await Json(set);
        pattern.GetProperty("effectiveFrom").GetString().Should().Be(Iso(from));
        pattern.GetProperty("shifts")[1].GetProperty("end").GetString().Should().Be("06:00");
        (await LedgerAsync(tenant)).Should().Be("organization.site_created.v1,organization.shift_pattern_set.v1");
        (await host.ScalarAsync<long>($"SELECT count(*) FROM organization.shift_instances WHERE site_id = '{site}'")).Should().Be(60, "2 shifts × 30 days");
        (await host.ScalarAsync<DateOnly>($"SELECT min(date) FROM organization.shift_instances WHERE site_id = '{site}'")).Should().Be(Today());
        (await host.ScalarAsync<DateOnly>($"SELECT max(date) FROM organization.shift_instances WHERE site_id = '{site}'")).Should().Be(Today().AddDays(29));
        (await Items(await host.SendAsync(ApiCall.Get($"/api/v1/organization/sites/{site}/shift-patterns") with { Token = token }))).Should().ContainSingle();
        (await Items(await host.SendAsync(ApiCall.Get($"/api/v1/organization/sites/{site}/shift-instances") with { Token = token })))
            .Should().HaveCount(60, "without a range: the next 30 days, as stored");
    }

    [Fact]
    public async Task A_new_version_changes_only_the_future_and_the_past_cannot_change()
    {
        var (tenant, token, site) = await SiteAsync();
        await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{site}/shift-patterns/{Iso(Today().AddDays(-10))}", TwoTwelves) with { Token = token });
        var change = Today().AddDays(10);

        (await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{site}/shift-patterns/{Iso(change)}", ThreeEights) with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await host.ScalarAsync<string>($"SELECT string_agg(DISTINCT shift_code, ',' ORDER BY shift_code) FROM organization.shift_instances WHERE site_id = '{site}' AND date < '{Iso(change)}'"))
            .Should().Be("DAY,NIGHT");
        (await host.ScalarAsync<string>($"SELECT string_agg(DISTINCT shift_code, ',' ORDER BY shift_code) FROM organization.shift_instances WHERE site_id = '{site}' AND date >= '{Iso(change)}'"))
            .Should().Be("A,M,N");

        foreach (var past in new[] { Today(), Today().AddDays(-1) })
        {
            var refused = await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{site}/shift-patterns/{Iso(past)}", ThreeEights) with { Token = token });
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await Json(refused)).GetProperty("code").GetString().Should().Be("organization.date_in_past");
        }

        (await host.SendAsync(ApiCall.Delete($"/api/v1/organization/sites/{site}/shift-patterns/{Iso(Today().AddDays(-10))}") with { Token = token })).StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "a version in effect stays");
        (await host.SendAsync(ApiCall.Delete($"/api/v1/organization/sites/{site}/shift-patterns/{Iso(change)}") with { Token = token })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await host.ScalarAsync<long>($"SELECT count(*) FROM organization.shift_instances WHERE site_id = '{site}' AND shift_code IN ('M', 'A', 'N')")).Should().Be(0);
        (await LedgerAsync(tenant)).Should().EndWith("organization.shift_pattern_set.v1,organization.shift_pattern_set.v1,organization.shift_pattern_removed.v1");
    }

    [Fact]
    public async Task A_non_working_day_removes_its_shifts_and_putting_it_back_restores_them()
    {
        var (tenant, token, site) = await SiteAsync();
        await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{site}/shift-patterns/{Iso(Today())}", TwoTwelves) with { Token = token });
        var holiday = Today().AddDays(5);

        var set = await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{site}/non-working-days/{Iso(holiday)}", new { kind = "public-holiday", name = "Fête du travail" }) with { Token = token });

        set.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(set)).GetProperty("kind").GetString().Should().Be("public-holiday");
        (await host.ScalarAsync<long>($"SELECT count(*) FROM organization.shift_instances WHERE site_id = '{site}' AND date = '{Iso(holiday)}'")).Should().Be(0);
        var listed = await Items(await host.SendAsync(ApiCall.Get($"/api/v1/organization/sites/{site}/non-working-days?from={Iso(Today())}&to={Iso(Today().AddDays(365))}") with { Token = token }));
        listed.Single().GetProperty("name").GetString().Should().Be("Fête du travail");

        (await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{site}/non-working-days/{Iso(Today().AddDays(-1))}", new { kind = "closure", name = "x" }) with { Token = token }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "the past is not rewritten");
        (await host.SendAsync(ApiCall.Delete($"/api/v1/organization/sites/{site}/non-working-days/{Iso(holiday)}") with { Token = token })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await host.ScalarAsync<long>($"SELECT count(*) FROM organization.shift_instances WHERE site_id = '{site}' AND date = '{Iso(holiday)}'")).Should().Be(2);
        (await LedgerAsync(tenant)).Should().EndWith("organization.non_working_day_set.v1,organization.non_working_day_removed.v1");
    }

    [Fact]
    public async Task Any_range_is_computed_across_clock_changes_without_being_stored()
    {
        var (_, token, site) = await SiteAsync(Site("NORD") with { TimeZone = "Europe/Paris" });
        await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{site}/shift-patterns/2026-01-01", TwoTwelves) with { Token = token });

        var march = await Items(await host.SendAsync(ApiCall.Get($"/api/v1/organization/sites/{site}/shift-instances?from=2026-03-28&to=2026-03-28") with { Token = token }));
        var october = await Items(await host.SendAsync(ApiCall.Get($"/api/v1/organization/sites/{site}/shift-instances?from=2026-10-24&to=2026-10-24") with { Token = token }));

        march.Single(s => s.GetProperty("code").GetString() == "NIGHT").GetProperty("lengthMinutes").GetInt32().Should().Be(11 * 60);
        october.Single(s => s.GetProperty("code").GetString() == "NIGHT").GetProperty("lengthMinutes").GetInt32().Should().Be(13 * 60);
        october[0].GetProperty("startsAt").GetDateTimeOffset().Should().Be(new DateTimeOffset(2026, 10, 24, 4, 0, 0, TimeSpan.Zero));
        (await host.SendAsync(ApiCall.Get($"/api/v1/organization/sites/{site}/shift-instances?from=2026-01-01&to=2027-01-02") with { Token = token })).StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "at most 366 days");
        (await host.SendAsync(ApiCall.Get($"/api/v1/organization/sites/{site}/shift-instances?from=2026-02-01&to=2026-01-01") with { Token = token })).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_site_manager_sets_shifts_of_their_site_only_and_an_operator_only_reads()
    {
        var (tenant, admin, north) = await SiteAsync();
        var south = await host.CreateSiteAsync(admin, Site("SUD"));
        host.SiteOf[OrganizationHost.SiteManager] = north;
        host.SiteOf[OrganizationHost.Operator] = north;
        var manager = TestTokens.ForTenant(tenant, OrganizationHost.SiteManager);
        var operatorToken = TestTokens.ForTenant(tenant, OrganizationHost.Operator);

        (await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{north}/shift-patterns/{Iso(Today())}", TwoTwelves) with { Token = manager })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{south}/shift-patterns/{Iso(Today())}", TwoTwelves) with { Token = manager })).StatusCode
            .Should().Be(HttpStatusCode.NotFound, "another site does not exist for them");
        (await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{north}/non-working-days/{Iso(Today().AddDays(1))}", new { kind = "closure", name = "x" }) with { Token = operatorToken }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Items(await host.SendAsync(ApiCall.Get($"/api/v1/organization/sites/{north}/shift-instances?from={Iso(Today())}&to={Iso(Today())}") with { Token = operatorToken })))
            .Should().HaveCount(2);
    }

    [Fact]
    public async Task Reading_every_site_does_not_extend_changing_shifts_beyond_the_managed_site()
    {
        var (tenant, admin, north) = await SiteAsync();
        var south = await host.CreateSiteAsync(admin, Site("SUD"));
        host.SiteOf[OrganizationHost.ManagerAndExecutive] = north;
        var token = TestTokens.ForTenant(tenant, OrganizationHost.ManagerAndExecutive);

        (await host.SendAsync(ApiCall.Get($"/api/v1/organization/sites/{south}/shift-patterns") with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK, "the executive role reads it");
        var refused = await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{south}/shift-patterns/{Iso(Today())}", TwoTwelves) with { Token = token });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Json(refused)).GetProperty("code").GetString().Should().Be("organization.site_not_managed");
        (await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{north}/shift-patterns/{Iso(Today())}", TwoTwelves) with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Archiving_a_site_removes_its_future_shifts_and_refuses_new_ones_and_restoring_brings_them_back()
    {
        var (_, token, site) = await SiteAsync();
        await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{site}/shift-patterns/{Iso(Today().AddDays(1))}", TwoTwelves) with { Token = token });

        await host.SendAsync(ApiCall.Post($"/api/v1/organization/sites/{site}/archive") with { Token = token });

        (await host.ScalarAsync<long>($"SELECT count(*) FROM organization.shift_instances WHERE site_id = '{site}'")).Should().Be(0);
        var refused = await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{site}/shift-patterns/{Iso(Today().AddDays(2))}", ThreeEights) with { Token = token });
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(refused)).GetProperty("code").GetString().Should().Be("organization.site_archived");

        await host.SendAsync(ApiCall.Post($"/api/v1/organization/sites/{site}/restore") with { Token = token });
        (await host.ScalarAsync<long>($"SELECT count(*) FROM organization.shift_instances WHERE site_id = '{site}'")).Should().Be(58, "29 days from tomorrow");
    }

    [Fact]
    public async Task Overlapping_shifts_are_refused_with_the_codes_involved()
    {
        var (_, token, site) = await SiteAsync();
        var overlapping = new
        {
            shifts = new[]
            {
                new { code = "DAY", name = "Jour", start = "06:00", end = "18:00", days = Week },
                new { code = "LONG", name = "Longue", start = "17:00", end = "20:00", days = new[] { "fri" } },
            },
        };

        var refused = await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{site}/shift-patterns/{Iso(Today())}", overlapping) with { Token = token });

        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await Json(refused);
        problem.GetProperty("code").GetString().Should().Be("organization.shifts_overlap");
        problem.GetProperty("shifts").GetString().Should().Be("DAY,LONG");
    }

    [Fact]
    public async Task The_generator_fills_missing_days_is_idempotent_and_never_touches_a_started_shift()
    {
        var (_, token, site) = await SiteAsync();
        await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{site}/shift-patterns/{Iso(Today().AddDays(-1))}", TwoTwelves) with { Token = token });
        await host.ScalarAsync<int>($"DELETE FROM organization.shift_instances WHERE site_id = '{site}' AND date > '{Iso(Today().AddDays(1))}' RETURNING 1");
        var started = DateTimeOffset.UtcNow.AddHours(-1); // under way now, whatever the time of day the test runs
        await host.ScalarAsync<int>(
            $"UPDATE organization.shift_instances SET starts_at = '{started:O}', ends_at = '{started.AddHours(2):O}', shift_name = 'Changée' WHERE site_id = '{site}' AND date = '{Iso(Today())}' AND shift_code = 'DAY' RETURNING 1");

        var run = await host.Services.GetRequiredService<GenerateShiftInstances>().RunAsync(Ct);

        run.Failed.Should().Be(0);
        (await host.ScalarAsync<long>($"SELECT count(*) FROM organization.shift_instances WHERE site_id = '{site}'")).Should().Be(60);
        (await host.ScalarAsync<string>($"SELECT shift_name FROM organization.shift_instances WHERE site_id = '{site}' AND date = '{Iso(Today())}' AND shift_code = 'DAY'"))
            .Should().Be("Changée", "a shift that has started is never changed");
        var again = await host.Services.GetRequiredService<GenerateShiftInstances>().RunAsync(Ct);
        (again.Added + again.Changed + again.Removed).Should().Be(0, "a second run has nothing to do");
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task Many_people_setting_the_same_pattern_or_day_at_once_never_get_a_server_error()
    {
        // Hardening plan H-C1: a pattern or non-working day is set by its date (a PUT of the whole thing). Saved at the
        // same moment by several people, each answer is the saved state or a 409 (try again), never a 500, and one
        // row is stored per date with the shifts that follow from it.
        var (_, token, site) = await SiteAsync();
        var from = Iso(Today().AddDays(5));
        var day = Iso(Today().AddDays(9));
        object[] patterns = [TwoTwelves, ThreeEights, TwoTwelves, ThreeEights, TwoTwelves, ThreeEights];

        var sets = await Task.WhenAll(patterns.Select(p => host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{site}/shift-patterns/{from}", p) with { Token = token })));
        var days = await Task.WhenAll(Enumerable.Range(0, 6).Select(i =>
            host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{site}/non-working-days/{day}", new { kind = "public-holiday", name = $"Fête {i}" }) with { Token = token })));

        foreach (var answer in sets.Concat(days))
        {
            answer.StatusCode.Should().BeOneOf([HttpStatusCode.OK, HttpStatusCode.Conflict], await answer.Content.ReadAsStringAsync(Ct));
        }

        sets.Should().Contain(a => a.StatusCode == HttpStatusCode.OK);
        days.Should().Contain(a => a.StatusCode == HttpStatusCode.OK);
        (await host.ScalarAsync<long>($"SELECT count(*) FROM organization.shift_patterns WHERE site_id = '{site}'")).Should().Be(1);
        (await host.ScalarAsync<long>($"SELECT count(*) FROM organization.non_working_days WHERE site_id = '{site}'")).Should().Be(1);
    }

    [Fact]
    [Trait("TestCase", "TC-P2-FO-001")]
    public async Task Another_module_resolves_the_shift_of_an_entry_from_the_rules_even_outside_the_stored_days()
    {
        var (tenant, token, site) = await SiteAsync();
        await host.SendAsync(ApiCall.Put($"/api/v1/organization/sites/{site}/shift-patterns/{Iso(Today().AddDays(-60))}", TwoTwelves) with { Token = token });
        // 23:30 local in Tunis (UTC+1, no DST) 45 days ago: long before the stored window; it arrives late.
        var date = Today().AddDays(-45);
        var lateNight = new DateTimeOffset(date.ToDateTime(new TimeOnly(22, 30)), TimeSpan.Zero);

        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<BuildingBlocks.Tenancy.ITenantContext>().Set(new SharedKernel.Tenancy.TenantId(tenant));
        var calendar = scope.ServiceProvider.GetRequiredService<Contracts.IShiftCalendar>();
        var shift = await calendar.ResolveAsync(site, lateNight, Ct);
        var unknownSite = await calendar.ResolveAsync(Guid.CreateVersion7(), lateNight, Ct);

        (shift?.Code, shift?.Date, shift?.TimeZone).Should().Be(("NIGHT", date, Zone));
        shift!.StartsAt.Should().Be(new DateTimeOffset(date.ToDateTime(new TimeOnly(17, 0)), TimeSpan.Zero));
        unknownSite.Should().BeNull();
    }

    private async Task<(Guid Tenant, string Token, Guid Site)> SiteAsync(SiteInput? site = null)
    {
        var tenant = await host.ProvisionAsync();
        var token = TestTokens.ForTenant(tenant);
        return (tenant, token, await host.CreateSiteAsync(token, site ?? Site("NORD")));
    }

    private Task<string> LedgerAsync(Guid tenant) =>
        host.ScalarAsync<string>($"SELECT string_agg(event_type, ',' ORDER BY seq) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type LIKE 'organization.%'");
}
