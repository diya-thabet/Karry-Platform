using System.Diagnostics;
using System.Globalization;
using System.Net;
using ClosedXML.Excel;
using Karry.Modules.Assets.Application;
using Karry.Testing;

namespace Karry.Modules.Assets.Tests;

/// <summary>
/// The asset and meter imports through the Imports pipeline (US-P1-ORG-03, ADR-0027): a fleet file with errors is
/// reported cell by cell and never committed (TC-P1-ORG-001), 1,000 assets commit in under a minute (TC-P1-ORG-004), the
/// same file again changes nothing (TC-P1-ORG-002), and meter rows become readings that never go back.
/// </summary>
[Trait("Story", "US-P1-ORG-03")]
public sealed class AssetImportsTests(AssetsHost host) : IClassFixture<AssetsHost>
{
    private static readonly string[] AssetHeaders = ["Code", "Nom", "Type", "Site", "Marque", "Modèle", "N° de série", "Immatriculation", "Année", "Date d'acquisition"];

    private static readonly string[] MeterHeaders = ["Asset code", "Meter", "Reading", "Read on"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_fleet_of_1000_with_20_bad_rows_is_reported_cell_by_cell_never_committed_and_once_fixed_commits_in_under_a_minute()
    {
        var tenant = await CompanyWithSitesAsync("CAR-NORD", "CAR-SUD");
        var rows = Enumerable.Range(1, 1000).Select(i => Fleet(i)).ToList();
        var broken = rows.Select((row, index) => index % 50 == 7 ? Mistakes[index / 50 % Mistakes.Length](row) : row).ToList();

        var stopwatch = Stopwatch.StartNew();
        var job = await Imports.ImportAsync(tenant, "assets", Workbook(AssetHeaders, broken), Ct);
        var report = await Imports.JobAsync(tenant, job, Ct);
        (report.GetProperty("status").GetString(), report.GetProperty("rows").GetInt32()).Should().Be(("validated", 1000));
        var errors = await Imports.IssuesAsync(tenant, job, "error", Ct);
        errors.Select(e => e.Row).Distinct().Should().HaveCount(20, "20 rows are wrong, each reported");
        errors.Should().Contain([
            (9, "A9", "assets.code_invalid"),
            (59, "B59", "imports.value_required"),
            (109, "C109", "assets.type_invalid"),
            (159, "D159", "assets.site_invalid"),
            (209, "I209", "imports.number_invalid"),
            (259, "J259", "imports.date_invalid"),
            (309, "I309", "assets.year_invalid"),
        ]);
        (await Imports.RequestCommitAsync(tenant, job, Ct)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await host.UsageAsync(tenant)).Should().Be(0, "nothing is committed while one error remains");

        var fixedJob = await Imports.ImportAsync(tenant, "assets", Workbook(AssetHeaders, rows), Ct);
        (await Imports.JobAsync(tenant, fixedJob, Ct)).GetProperty("errors").GetInt32().Should().Be(0);
        (await Imports.RequestCommitAsync(tenant, fixedJob, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        await host.RunImportsAsync();
        stopwatch.Stop();

        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(60), "TC-P1-ORG-004: both files validated and the fleet committed");
        await FleetShouldBeCommittedAsync(tenant, fixedJob);
    }

    /// <summary>The thousand machines, each ledgered, with their types' default meters (100 haul trucks have hours and km).</summary>
    private async Task FleetShouldBeCommittedAsync(Guid tenant, Guid job)
    {
        var committed = await Imports.JobAsync(tenant, job, Ct);
        (committed.GetProperty("status").GetString(), committed.GetProperty("created").GetInt32()).Should().Be(("committed", 1000));
        (await host.UsageAsync(tenant)).Should().Be(1000);
        (await host.ScalarAsync<long>($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'assets.asset_registered.v1'")).Should().Be(1000);
        (await host.ScalarAsync<long>($"SELECT count(*) FROM assets.meters WHERE tenant_id = '{tenant}'")).Should().Be(1000 + 100, "the types' default meters: 100 haul trucks have hours and km");
    }

    [Fact]
    public async Task The_demo_scenario_reports_each_planted_mistake_on_its_cell_then_the_fixed_file_commits_the_60_machines()
    {
        var tenant = await CompanyWithSitesAsync("CAR-NORD", "LAV-SUD");
        string?[][] File(bool withMistakes) => [.. DemoFleetFile.Rows(withMistakes).Select(r => r.ToArray())];
        var headers = DemoFleetFile.Headers.ToArray();

        var job = await Imports.ImportAsync(tenant, "assets", Workbook(headers, File(withMistakes: true)), Ct);
        (await Imports.IssuesAsync(tenant, job, "error", Ct)).Select(i => (i.Row, i.Cell, i.Code))
            .Should().Equal(DemoFleetFile.ExpectedIssues.Select(i => (i.Row, (string?)i.Cell, (string?)i.Code)), "every planted mistake, and nothing else");
        (await Imports.IssuesAsync(tenant, job, "warning", Ct)).Should().BeEmpty();
        (await Imports.RequestCommitAsync(tenant, job, Ct)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var done = await Imports.ImportAndCommitAsync(tenant, "assets", Workbook(headers, File(withMistakes: false)), Ct);
        (done.GetProperty("created").GetInt32(), done.GetProperty("rows").GetInt32()).Should().Be((60, 60));
        (await host.ScalarAsync<long>($"SELECT count(*) FROM assets.assets a JOIN organization.sites s ON s.id = a.site_id WHERE a.tenant_id = '{tenant}' AND s.code = 'LAV-SUD'"))
            .Should().Be(14);
    }

    [Fact]
    public async Task The_same_file_again_changes_nothing_and_a_changed_row_changes_or_moves_its_asset()
    {
        var tenant = await CompanyWithSitesAsync("CAR-NORD", "CAR-SUD");
        var rows = Enumerable.Range(1, 5).Select(i => Fleet(i)).ToList();
        await Imports.ImportAndCommitAsync(tenant, "assets", Workbook(AssetHeaders, rows), Ct);

        var again = await Imports.ImportAsync(tenant, "assets", Workbook(AssetHeaders, rows), Ct);
        (await Imports.PreviewAsync(tenant, again, Ct)).Should().AllSatisfy(r => r.Action.Should().Be("unchanged"));
        await Imports.RequestCommitAsync(tenant, again, Ct);
        await host.RunImportsAsync();
        var repeated = await Imports.JobAsync(tenant, again, Ct);
        (repeated.GetProperty("created").GetInt32(), repeated.GetProperty("unchanged").GetInt32()).Should().Be((0, 5));
        (await host.UsageAsync(tenant)).Should().Be(5, "TC-P1-ORG-002: no duplicates");

        rows[1] = rows[1] with { Name = "Pelle renommée" };
        rows[2] = rows[2] with { Site = "car-nord" }; // PEL-0003 was on CAR-SUD; codes match without case
        var changed = await Imports.ImportAsync(tenant, "assets", Workbook(AssetHeaders, rows), Ct);
        (await Imports.PreviewAsync(tenant, changed, Ct)).Select(r => r.Action).Should().Equal("unchanged", "update", "update", "unchanged", "unchanged");
        await Imports.RequestCommitAsync(tenant, changed, Ct);
        await host.RunImportsAsync();

        (await Imports.JobAsync(tenant, changed, Ct)).GetProperty("updated").GetInt32().Should().Be(2);

        var twice = await Imports.ImportAsync(tenant, "assets", Workbook(AssetHeaders, [Fleet(7), Fleet(8), Fleet(7) with { Code = "pel-0007" }]), Ct);
        (await Imports.IssuesAsync(tenant, twice, "error", Ct)).Should().Equal((2, "A2", "imports.key_duplicate"), (4, "A4", "imports.key_duplicate"));
        (await Imports.PreviewAsync(tenant, twice, Ct)).Should().Equal(("PEL-0008", "create"));
        (await host.ScalarAsync<long>($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'assets.asset_changed.v1'")).Should().Be(1);
        (await host.ScalarAsync<long>($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'assets.asset_moved.v1'")).Should().Be(1);
    }

    [Fact]
    public async Task A_site_archived_between_the_preview_and_the_commit_stops_the_whole_file()
    {
        var tenant = await host.ProvisionAsync();
        await host.SiteAsync(tenant, "CAR-SUD");
        var north = await host.SiteAsync(tenant, "CAR-NORD");
        var job = await Imports.ImportAsync(tenant, "assets", Workbook(AssetHeaders, [.. Enumerable.Range(1, 4).Select(i => Fleet(i))]), Ct);
        (await Imports.JobAsync(tenant, job, Ct)).GetProperty("errors").GetInt32().Should().Be(0);
        (await Imports.RequestCommitAsync(tenant, job, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await host.AdminAsync(tenant, ApiCall.Post($"/api/v1/organization/sites/{north}/archive"))).IsSuccessStatusCode.Should().BeTrue();
        await host.RunImportsAsync();

        var after = await Imports.JobAsync(tenant, job, Ct);
        (after.GetProperty("status").GetString(), after.GetProperty("errors").GetInt32()).Should().Be(("validated", 2));
        (await Imports.IssuesAsync(tenant, job, "error", Ct)).Select(i => i.Code).Should().AllBe("assets.site_invalid");
        (await host.UsageAsync(tenant)).Should().Be(0, "the rows on the other site are not written either");
    }

    [Fact]
    public async Task Meter_rows_add_missing_meters_and_record_readings_that_never_go_back()
    {
        var tenant = await CompanyWithSitesAsync("CAR-NORD", "CAR-SUD");
        await Imports.ImportAndCommitAsync(tenant, "assets", Workbook(AssetHeaders, [Fleet(1), Fleet(2)]), Ct);
        var yesterday = DateTime.UtcNow.Date.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var file = Workbook(MeterHeaders,
        [
            ["PEL-0001", "hours", "4250.5", yesterday],
            ["pel-0001", "km", "120", null],
            ["PEL-0002", "hours", "-3", null],
            ["PEL-9999", "hours", "10", null],
            ["PEL-0002", "litres", "10", null],
        ]);
        var job = await Imports.ImportAsync(tenant, "meters", file, Ct);
        (await Imports.IssuesAsync(tenant, job, "error", Ct)).Should().Equal(
            (4, "C4", "assets.reading_invalid"),
            (5, "A5", "assets.asset_not_found"),
            (6, "B6", "assets.meter_kind_invalid"));
        (await Imports.PreviewAsync(tenant, job, Ct)).Should().Equal(("PEL-0001/hours", "update"), ("PEL-0001/km", "create"));

        var clean = await Imports.ImportAndCommitAsync(tenant, "meters", Workbook(MeterHeaders, [["PEL-0001", "hours", "4250.5", yesterday], ["PEL-0001", "km", "120", null]]), Ct);
        (clean.GetProperty("created").GetInt32(), clean.GetProperty("updated").GetInt32()).Should().Be((1, 1));
        (await host.ScalarAsync<decimal>($"SELECT last_value FROM assets.meters WHERE tenant_id = '{tenant}' AND kind = 'Hours' AND asset_id = (SELECT id FROM assets.assets WHERE tenant_id = '{tenant}' AND code = 'PEL-0001')"))
            .Should().Be(4250.5m);

        var backwards = await Imports.ImportAsync(tenant, "meters", Workbook(MeterHeaders, [["PEL-0001", "hours", "4250.5", null], ["PEL-0001", "km", "100", null]]), Ct);
        (await Imports.PreviewAsync(tenant, backwards, Ct)).Should().Equal(("PEL-0001/hours", "unchanged"));
        (await Imports.IssuesAsync(tenant, backwards, "error", Ct)).Should().Equal((3, "C3", "assets.reading_decreased"));
    }

    [Fact]
    public async Task Templates_list_only_the_companys_own_active_sites_and_new_assets_follow_the_plan_limit()
    {
        var tenant = await CompanyWithSitesAsync("CAR-NORD");
        await CompanyWithSitesAsync("AUTRE-SITE");

        using var template = await host.AdminAsync(tenant, ApiCall.Get("/api/v1/imports/templates/assets?language=fr"));
        template.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var workbook = new XLWorkbook(await template.Content.ReadAsStreamAsync(Ct)))
        {
            workbook.Worksheet(1).Row(1).CellsUsed().Select(c => c.GetText()).Should().Equal(AssetHeaders.Select((h, i) => i < 4 ? h + " *" : h));
            var lists = workbook.Worksheet("Listes");
            var sites = lists.Column(lists.Row(1).CellsUsed().Single(c => c.GetText() == "sites").Address.ColumnNumber).CellsUsed().Skip(1).Select(c => c.GetText());
            sites.Should().ContainSingle("another company's sites are never listed").Which.Should().Be("CAR-NORD");
        }

        host.Limits.ByTenant[tenant] = 2; // the grace allows 3
        var job = await Imports.ImportAsync(tenant, "assets", Workbook(AssetHeaders, [.. Enumerable.Range(1, 4).Select(i => Fleet(i) with { Site = "CAR-NORD" })]), Ct);
        var issues = await Imports.IssuesAsync(tenant, job, "error", Ct);
        issues.Should().Equal((0, null, "billing.limit_reached"));
    }

    /// <summary>The i-th machine: every tenth a haul truck, even ones on CAR-NORD.</summary>
    private static FleetRow Fleet(int i) => new()
    {
        Code = $"PEL-{i:0000}",
        Name = $"Engin {i}",
        Type = i % 10 == 0 ? "haul-truck" : "excavator",
        Site = i % 2 == 0 ? "CAR-NORD" : "CAR-SUD",
        Make = "Caterpillar",
        Model = "336",
        Serial = $"SN{i:000000}",
        Year = (2010 + (i % 12)).ToString(CultureInfo.InvariantCulture),
        AcquiredOn = "2019-03-15",
    };

    /// <summary>One mistake per row, in turn (rows 9, 59, 109, ... of the sheet).</summary>
    private static readonly Func<FleetRow, FleetRow>[] Mistakes =
    [
        row => row with { Code = "pel 0001!" },
        row => row with { Name = null },
        row => row with { Type = "rocket" },
        row => row with { Site = "NOWHERE" },
        row => row with { Year = "deux mille" },
        row => row with { AcquiredOn = "31/02/2020" },
        row => row with { Year = "1890" },
    ];

    /// <summary>A row of the fleet file, in the columns of <see cref="AssetHeaders"/>.</summary>
    private sealed record FleetRow
    {
        public string? Code { get; init; }

        public string? Name { get; init; }

        public string? Type { get; init; }

        public string? Site { get; init; }

        public string? Make { get; init; }

        public string? Model { get; init; }

        public string? Serial { get; init; }

        public string? Plate { get; init; }

        public string? Year { get; init; }

        public string? AcquiredOn { get; init; }

        public string?[] Cells => [Code, Name, Type, Site, Make, Model, Serial, Plate, Year, AcquiredOn];
    }

    private static byte[] Workbook(string[] headers, IEnumerable<FleetRow> rows) => Workbook(headers, rows.Select(r => r.Cells).ToArray());

    private static byte[] Workbook(string[] headers, string?[][] rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Données");
        WriteRow(sheet, 1, headers);
        for (var r = 0; r < rows.Length; r++)
        {
            WriteRow(sheet, r + 2, rows[r]);
        }

        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    /// <summary>The row's cells from column A; an empty cell is left blank.</summary>
    private static void WriteRow(IXLWorksheet sheet, int row, string?[] cells)
    {
        foreach (var (value, column) in cells.Select((value, index) => (value, index + 1)).Where(cell => cell.value is not null))
        {
            sheet.Cell(row, column).Value = value;
        }
    }

    private ImportDriver Imports => new(host.Client, host.RunImportsAsync);

    /// <summary>A new company with these sites.</summary>
    private async Task<Guid> CompanyWithSitesAsync(params string[] sites)
    {
        var tenant = await host.ProvisionAsync();
        foreach (var site in sites)
        {
            await host.SiteAsync(tenant, site);
        }

        return tenant;
    }

}
