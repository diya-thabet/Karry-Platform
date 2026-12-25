using System.Net;
using System.Text.Json;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using static Karry.Modules.FieldOps.Tests.FieldOpsCalls;

namespace Karry.Modules.FieldOps.Tests;

/// <summary>
/// The portal's reading of shift entries (ADR-0034 §7) over HTTP: current versions newest first with filters and pages,
/// an entry with all its versions, meter values with their unit, and only the caller's sites (ADR-0022).
/// </summary>
[Trait("Story", "US-P2-FO-01")]
public sealed class EntriesApiTests(FieldOpsHost host) : IClassFixture<FieldOpsHost>
{
    private static readonly DateTimeOffset Morning = new(2026, 11, 9, 6, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Entries_are_listed_as_they_stand_newest_first_page_by_page_with_their_unit_and_usage()
    {
        var tenant = await host.ProvisionAsync();
        var (site, asset, person) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var (first, second, third) = (Id(1), Id(2), Id(3));
        await host.InsertAsync(tenant, new(new(site, asset, person), first, "10.0"));
        await host.InsertAsync(tenant, new(new(site, asset, person), second, "100.0"));
        await host.InsertAsync(tenant, new(new(site, asset, person), second, "100.0") { Version = 2, End = "108.5", Flags = ["RULE-FO-02"] });
        await host.InsertAsync(tenant, new(new(site, asset, person), third, "20.0"));

        var page = await Json(await host.GetAsync("/entries?limit=2", Admin(tenant)));
        var rest = await Json(await host.GetAsync($"/entries?limit=2&cursor={second}", Admin(tenant)));

        Ids(page).Should().Equal(third, second);
        page.GetProperty("nextCursor").GetGuid().Should().Be(second);
        Ids(rest).Should().Equal(first);
        rest.GetProperty("nextCursor").ValueKind.Should().Be(JsonValueKind.Null);
        var closed = page.GetProperty("items")[1];
        (closed.GetProperty("version").GetInt32(), closed.GetProperty("status").GetString(), closed.GetProperty("unit").GetString(), closed.GetProperty("meterKind").GetString())
            .Should().Be((2, "closed", "h", "hours"));
        (closed.GetProperty("startValue").GetDecimal(), closed.GetProperty("endValue").GetDecimal(), closed.GetProperty("usage").GetDecimal()).Should().Be((100.0m, 108.5m, 8.5m));
        closed.GetProperty("flags").EnumerateArray().Select(f => f.GetString()).Should().Equal("RULE-FO-02");
        closed.GetProperty("shift").GetProperty("code").GetString().Should().Be("D");
        closed.GetProperty("shift").GetProperty("date").GetString().Should().Be("2026-11-09");
        page.GetProperty("items")[0].GetProperty("usage").ValueKind.Should().Be(JsonValueKind.Null, "an open entry has no usage yet");
        closed.GetProperty("startLocation").ValueKind.Should().Be(JsonValueKind.Null, "no location was given");
    }

    [Fact]
    public async Task Entries_are_filtered_by_site_shift_machine_operator_status_and_flags()
    {
        var tenant = await host.ProvisionAsync();
        var (site, otherSite, asset, otherAsset, person, otherPerson) =
            (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var (plain, elsewhere, night, flagged) = (Id(11), Id(12), Id(13), Id(14));
        await host.InsertAsync(tenant, new(new(site, asset, person), plain, "1.0"));
        await host.InsertAsync(tenant, new(new(otherSite, otherAsset, otherPerson), elsewhere, "1.0"));
        await host.InsertAsync(tenant, new(new(site, asset, person), night, "1.0") { ShiftCode = "N" });
        await host.InsertAsync(tenant, new(new(site, asset, person), night, "1.0") { Version = 2, End = "2.0", ShiftCode = "N" });
        await host.InsertAsync(tenant, new(new(site, asset, otherPerson), flagged, "1.0") { Flags = ["OVERLAP"] });

        async Task<List<Guid>> Find(string query) => Ids(await Json(await host.GetAsync($"/entries?{query}", Admin(tenant))));

        (await Find($"siteId={otherSite}")).Should().Equal(elsewhere);
        (await Find($"assetId={asset}")).Should().Equal(flagged, night, plain);
        (await Find($"operatorId={otherPerson}")).Should().Equal(flagged, elsewhere);
        (await Find("shiftDate=2026-11-09&shiftCode=N")).Should().Equal(night);
        (await Find("shiftDate=2026-11-10")).Should().BeEmpty();
        (await Find("status=closed")).Should().Equal(night);
        (await Find("status=open")).Should().Equal(flagged, elsewhere, plain);
        (await Find("flagged=true")).Should().Equal(flagged);
        (await Find("flagged=false")).Should().Equal(night, elsewhere, plain);
        (await Find($"ids={plain}&ids={night}")).Should().Equal(night, plain);
        (await Json(await host.GetAsync($"/entries?ids={night}", Admin(tenant)))).GetProperty("items")[0].GetProperty("version").GetInt32()
            .Should().Be(2, "by ID too, an entry as it stands");
        var tooMany = await host.GetAsync("/entries?" + string.Join('&', Enumerable.Range(0, 201).Select(_ => $"ids={Guid.CreateVersion7()}")), Admin(tenant));
        tooMany.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(tooMany)).GetProperty("code").GetString().Should().Be("fieldops.ids_invalid");
    }

    [Fact]
    public async Task An_entry_comes_with_every_version_oldest_first_and_an_unknown_one_is_not_found()
    {
        var tenant = await host.ProvisionAsync();
        var (site, asset, person, entry) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Id(21));
        await host.InsertAsync(tenant, new(new(site, asset, person), entry, "50.0"));
        await host.InsertAsync(tenant, new(new(site, asset, person), entry, "50.0") { Version = 2, End = "58.0" });

        var detail = await Json(await host.GetAsync($"/entries/{entry}", Admin(tenant)));
        var unknown = await host.GetAsync($"/entries/{Guid.CreateVersion7()}", Admin(tenant));

        detail.GetProperty("entry").GetProperty("version").GetInt32().Should().Be(2);
        detail.GetProperty("versions").EnumerateArray().Select(v => (v.GetProperty("version").GetInt32(), v.GetProperty("status").GetString()))
            .Should().Equal((1, "open"), (2, "closed"));
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Json(unknown)).GetProperty("code").GetString().Should().Be("fieldops.entry_not_found");
    }

    [Fact]
    [Trait("Story", "US-P1-IAM-03")]
    public async Task A_site_manager_reads_the_entries_of_their_site_only_and_an_operator_none()
    {
        var tenant = await host.ProvisionAsync();
        var (site, otherSite, asset, person) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var (mine, theirs) = (Id(31), Id(32));
        await host.InsertAsync(tenant, new(new(site, asset, person), mine, "1.0"));
        await host.InsertAsync(tenant, new(new(otherSite, asset, person), theirs, "1.0"));
        host.SiteOf[FieldOpsHost.SiteManager] = site;

        var manager = TestTokens.ForTenant(tenant, FieldOpsHost.SiteManager);
        Ids(await Json(await host.GetAsync("/entries", manager))).Should().Equal(mine);
        Ids(await Json(await host.GetAsync($"/entries?siteId={otherSite}", manager))).Should().BeEmpty();
        (await host.GetAsync($"/entries/{theirs}", manager)).StatusCode.Should().Be(HttpStatusCode.NotFound, "outside their sites it does not exist for them");
        (await host.GetAsync($"/entries/{mine}", manager)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await host.GetAsync("/entries", TestTokens.ForTenant(tenant, FieldOpsHost.Operator))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Entries_are_filtered_by_a_period_of_shift_dates_both_ends_included()
    {
        // A machine's or a person's history, or an export, over the dates the person chose (owner's UI review).
        var tenant = await host.ProvisionAsync();
        var (site, asset, person) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var (first, second, third) = (Id(41), Id(42), Id(43));
        await host.InsertAsync(tenant, new(new(site, asset, person), first, "1.0") { ShiftDate = new DateOnly(2026, 11, 1) });
        await host.InsertAsync(tenant, new(new(site, asset, person), second, "2.0") { ShiftDate = new DateOnly(2026, 11, 5) });
        await host.InsertAsync(tenant, new(new(site, asset, person), third, "3.0") { ShiftDate = new DateOnly(2026, 11, 9) });

        async Task<List<Guid>> Find(string query) => Ids(await Json(await host.GetAsync($"/entries?assetId={asset}&{query}", Admin(tenant))));

        (await Find("from=2026-11-01&to=2026-11-05")).Should().Equal(second, first);
        (await Find("from=2026-11-05")).Should().Equal(third, second);
        (await Find("to=2026-11-04")).Should().Equal(first);
        (await Find("from=2026-11-06&to=2026-11-08")).Should().BeEmpty();
    }

    [Theory]
    [InlineData("from=2026-11-09&to=2026-11-01", "fieldops.period_invalid")]
    [InlineData("limit=0", "fieldops.limit_invalid")]
    [InlineData("limit=201", "fieldops.limit_invalid")]
    [InlineData("status=pending", "fieldops.status_invalid")]
    public async Task A_search_with_a_wrong_value_is_refused(string query, string code)
    {
        var tenant = await host.ProvisionAsync();

        var response = await host.GetAsync($"/entries?{query}", Admin(tenant));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(response)).GetProperty("code").GetString().Should().Be(code);
    }

    /// <summary>Entry IDs in a known order (UUIDv7 from a timestamp): a higher <paramref name="n"/> is newer.</summary>
    private static Guid Id(int n) => Guid.CreateVersion7(Morning.AddSeconds(n));

    [Fact]
    [Trait("Story", "US-P2-SIG-05")]
    public async Task A_shifts_entries_for_its_report_are_the_current_versions_of_that_site_date_and_shift()
    {
        var tenant = await host.ProvisionAsync();
        var (site, elsewhere, asset, person) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var (first, second, night, other) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await host.InsertAsync(tenant, new(new(site, asset, person), second, "200.0"));
        await host.InsertAsync(tenant, new(new(site, asset, person), second, "200.0") { Version = 2, End = "208.5", Flags = ["RULE-FO-02"] });
        await host.InsertAsync(tenant, new(new(site, asset, person), first, "100.0") { End = "108.0" });
        await host.InsertAsync(tenant, new(new(site, asset, person), night, "300.0") { End = "305.0", ShiftCode = "N" });
        await host.InsertAsync(tenant, new(new(elsewhere, asset, person), other, "400.0") { End = "401.0" });

        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Karry.BuildingBlocks.Tenancy.ITenantContext>().Set(new Karry.SharedKernel.Tenancy.TenantId(tenant));
        var entries = await scope.ServiceProvider.GetRequiredService<Contracts.IShiftEntriesOfShift>().OfShiftAsync(site, new DateOnly(2026, 11, 9), "D", Ct);

        entries.Select(e => (e.RootId, e.Version, e.StartValue, e.EndValue, e.Status)).Should().BeEquivalentTo(
            [(first, 1, 100.0m, (decimal?)108.0m, "closed"), (second, 2, 200.0m, (decimal?)208.5m, "closed")],
            "another shift's and another site's entries are left out, and only the current version is printed");
        entries.Single(e => e.RootId == second).Flags.Should().Equal("RULE-FO-02");
        entries.Should().OnlyContain(e => e.MeterKind == "hours" && e.OperatorId == person && e.AssetId == asset);
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-018")]
    public async Task A_machines_meter_around_an_instant_is_what_its_entries_start_and_end_say_of_its_own_meter_kind()
    {
        var tenant = await host.ProvisionAsync();
        var (site, asset, elsewhere, person) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await host.InsertAsync(tenant, new(new(site, asset, person), Guid.CreateVersion7(), "100.0") { End = "108.5" });
        await host.InsertAsync(tenant, new(new(site, elsewhere, person), Guid.CreateVersion7(), "5000.0") { End = "5001.0" });

        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Karry.BuildingBlocks.Tenancy.ITenantContext>().Set(new Karry.SharedKernel.Tenancy.TenantId(tenant));
        var readings = scope.ServiceProvider.GetRequiredService<Contracts.IShiftMeterReadings>();
        var day = new DateTimeOffset(2026, 11, 9, 0, 0, 0, TimeSpan.Zero);

        var during = await readings.AroundAsync(asset, "hours", day.AddHours(10), Ct);
        var before = await readings.AroundAsync(asset, "hours", day.AddHours(5), Ct);
        var after = await readings.AroundAsync(asset, "hours", day.AddHours(15), Ct);
        var wrongKind = await readings.AroundAsync(asset, "km", day.AddHours(10), Ct);

        (during.Before?.Value, during.After?.Value).Should().Be((100.0m, 108.5m), "the start at 06:05 and the end at 14:00 bracket 10:00");
        (before.Before, before.After?.Value).Should().Be((null, 100.0m));
        (after.Before?.Value, after.After).Should().Be((108.5m, null));
        (wrongKind.Before, wrongKind.After).Should().Be((null, null), "a km meter is not compared with hours");
    }

    [Fact]
    [Trait("Story", "US-P4-MNT-11")]
    public async Task Entries_open_during_a_period_are_read_a_page_at_a_time_and_each_once()
    {
        var tenant = await host.ProvisionAsync();
        var (site, asset, person) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var ids = Enumerable.Range(0, 3).Select(Id).ToList();
        foreach (var n in Enumerable.Range(0, 3))
        {
            await host.InsertAsync(tenant, new(new(site, asset, person), ids[n], "100.0") { End = n == 2 ? null : "108.5" }); // the third is still open
        }

        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Karry.BuildingBlocks.Tenancy.ITenantContext>().Set(new Karry.SharedKernel.Tenancy.TenantId(tenant));
        var reader = scope.ServiceProvider.GetRequiredService<Application.IShiftEntryReader>();
        var day = new DateTimeOffset(2026, 11, 9, 0, 0, 0, TimeSpan.Zero);
        async Task<List<Guid>> During(int from, int to)
        {
            var found = new List<Guid>();
            var query = new Application.EntryQuery(null, 2) { AssetId = asset, During = new Application.InstantRange(day.AddHours(from), day.AddHours(to)) };
            await foreach (var page in Application.EntryPages.PagesAsync(reader, query, Ct))
            {
                found.AddRange(page.Select(e => e.RootId));
            }

            return found;
        }

        (await During(13, 20)).Should().Equal(ids[2], ids[1], ids[0]);
        (await During(14, 20)).Should().Equal(ids[2]);
        (await During(1, 6)).Should().BeEmpty("they start at 06:05");
    }

    private static List<Guid> Ids(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
}
