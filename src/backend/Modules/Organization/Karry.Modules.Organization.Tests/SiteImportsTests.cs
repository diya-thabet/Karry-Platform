using System.Net;
using System.Text.Json;
using ClosedXML.Excel;
using Karry.Modules.Organization.Application;
using Karry.Testing;
using static Karry.Modules.Organization.Tests.OrganizationCalls;

namespace Karry.Modules.Organization.Tests;

/// <summary>
/// The site import through the Imports pipeline (US-P1-ORG-03, ADR-0027): errors are reported on their cells and block
/// the whole file, the same file again changes nothing (TC-P1-ORG-002), a changed row changes its site and keeps its
/// boundary, an archived site is refused, and the site limit counts the file's creations.
/// </summary>
[Trait("Story", "US-P1-ORG-03")]
public sealed class SiteImportsTests(OrganizationHost host) : IClassFixture<OrganizationHost>
{
    private static readonly string[] Headers = ["Code", "Nom", "Type", "Adresse", "Ville", "Gouvernorat / région", "Code postal", "Pays", "Latitude", "Longitude", "Fuseau horaire", "Devise"];

    private static readonly double[][] Triangle = [[10.14, 36.40], [10.15, 36.40], [10.15, 36.41], [10.14, 36.40]];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ImportDriver Imports => new(host.Client, host.RunImportsAsync);

    [Fact]
    public async Task Errors_are_reported_on_their_cells_and_block_the_file_and_the_fixed_file_creates_the_sites()
    {
        var tenant = await host.ProvisionAsync();
        Row[] rows =
        [
            Site("car-nord"),
            Site("CAR-SUD") with { Latitude = "abc" },
            Site("CAR-EST") with { Latitude = "95" },
            Site("CAR-OUEST") with { Country = "XX" },
            Site("SAB-01") with { Type = "beach" },
            Site("SAB-02") with { TimeZone = "Mars/Olympus" },
            Site("SAB-03") with { Name = null },
            Site("CAR-NORD"),
        ];

        var job = await Imports.ImportAsync(tenant, "sites", Workbook(rows), Ct);

        (await Imports.IssuesAsync(tenant, job, "error", Ct)).Should().BeEquivalentTo([
            (2, "A2", "imports.key_duplicate"),
            (3, "I3", "imports.number_invalid"),
            (4, "I4", "organization.site_location_invalid"),
            (5, "D5", "organization.site_address_invalid"),
            (6, "C6", "organization.site_type_invalid"),
            (7, "K7", "organization.time_zone_unknown"),
            (8, "B8", "imports.value_required"),
            (9, "A9", "imports.key_duplicate"),
        ]);
        (await Imports.RequestCommitAsync(tenant, job, Ct)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await CountAsync(tenant)).Should().Be(0);

        var good = await Imports.ImportAndCommitAsync(tenant, "sites", Workbook(Site("CAR-NORD"), Site("CAR-SUD") with { TimeZone = null, Currency = "eur" }), Ct);

        good.GetProperty("created").GetInt32().Should().Be(2);
        (await host.ScalarAsync<long>($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'organization.site_created.v1'")).Should().Be(2);
        (await host.ScalarAsync<string>($"SELECT time_zone || '/' || currency FROM organization.sites WHERE tenant_id = '{tenant}' AND code = 'CAR-SUD'"))
            .Should().Be(await host.ScalarAsync<string>($"SELECT time_zone FROM tenancy.tenants WHERE id = '{tenant}'") + "/EUR", "an empty time zone is the company's");
    }

    [Fact]
    public async Task The_same_file_again_changes_nothing_a_changed_row_keeps_the_boundary_and_an_archived_site_is_refused()
    {
        var tenant = await host.ProvisionAsync();
        var drawn = await CreateWithBoundaryAsync(tenant, "CAR-NORD");
        Row[] rows = [Site("CAR-NORD"), Site("CAR-SUD"), Site("SAB-01")];
        await Imports.ImportAndCommitAsync(tenant, "sites", Workbook(rows), Ct);

        var again = await Imports.ImportAsync(tenant, "sites", Workbook(rows), Ct);
        (await Imports.PreviewAsync(tenant, again, Ct)).Select(r => r.Action).Should().AllBe("unchanged", "TC-P1-ORG-002");
        var repeated = await Imports.CommitAsync(tenant, again, Ct);
        (repeated.GetProperty("created").GetInt32(), repeated.GetProperty("unchanged").GetInt32()).Should().Be((0, 3));
        (await CountAsync(tenant)).Should().Be(3);

        rows[0] = rows[0] with { Name = "Carrière Nord renommée" };
        var renamed = await Imports.ImportAndCommitAsync(tenant, "sites", Workbook(rows), Ct);
        renamed.GetProperty("updated").GetInt32().Should().Be(1);
        var site = await Json(await host.SendAsync(ApiCall.Get($"/api/v1/organization/sites/{drawn}") with { Token = TestTokens.ForTenant(tenant, "admin-1") }));
        site.GetProperty("name").GetString().Should().Be("Carrière Nord renommée");
        site.GetProperty("boundary").ValueKind.Should().Be(JsonValueKind.Object, "the template carries no boundary, so the drawn one stays");

        (await host.SendAsync(ApiCall.Post($"/api/v1/organization/sites/{drawn}/archive") with { Token = TestTokens.ForTenant(tenant, "admin-1") })).IsSuccessStatusCode.Should().BeTrue();
        var archived = await Imports.ImportAsync(tenant, "sites", Workbook(rows), Ct);
        (await Imports.IssuesAsync(tenant, archived, "error", Ct)).Should().ContainSingle().Which.Should().Be((2, "A2", "organization.site_archived"));
    }

    [Fact]
    [Trait("Story", "US-P5-INV-09")]
    public async Task A_file_does_not_change_the_currency_of_a_site_whose_stores_hold_stock()
    {
        var tenant = await host.ProvisionAsync(); // a new company uses EUR
        var valued = await CreateWithBoundaryAsync(tenant, "CAR-NORD");
        await CreateWithBoundaryAsync(tenant, "CAR-SUD");
        host.Valued.CurrencyOf[valued] = "EUR";

        var refused = await Imports.ImportAsync(tenant, "sites", Workbook(Site("CAR-NORD") with { Currency = "TND" }, Site("CAR-SUD") with { Currency = "TND" }), Ct);

        (await Imports.IssuesAsync(tenant, refused, "error", Ct)).Should().ContainSingle().Which.Should().Be((2, "L2", "organization.site_currency_in_use"));
        (await Imports.ImportAndCommitAsync(tenant, "sites", Workbook(Site("CAR-NORD") with { Currency = "EUR" }), Ct)).GetProperty("updated").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task The_site_limit_counts_every_site_the_file_would_create()
    {
        var tenant = await host.ProvisionAsync();
        host.Limits.ByTenant[tenant] = 2; // blocked from 3 sites on (2 + 10 % rounded up)

        var tooMany = await Imports.ImportAsync(tenant, "sites", Workbook(Site("S-01"), Site("S-02"), Site("S-03"), Site("S-04")), Ct);
        (await Imports.IssuesAsync(tenant, tooMany, "error", Ct)).Should().ContainSingle().Which.Should().Be((0, null, "billing.limit_reached"));

        (await Imports.ImportAndCommitAsync(tenant, "sites", Workbook(Site("S-01"), Site("S-02"), Site("S-03")), Ct)).GetProperty("created").GetInt32().Should().Be(3);
    }

    private static Row Site(string code) => new()
    {
        Code = code,
        Name = $"Carrière {code}",
        Type = "quarry",
        Address = "Route de Zaghouan km 12",
        City = "Zaghouan",
        PostalCode = "1100",
        Country = "TN",
        Latitude = "36.4029",
        Longitude = "10.1429",
        TimeZone = "Africa/Tunis",
    };

    private sealed record Row
    {
        public string? Code { get; init; }

        public string? Name { get; init; }

        public string? Type { get; init; }

        public string? Address { get; init; }

        public string? City { get; init; }

        public string? Region { get; init; }

        public string? PostalCode { get; init; }

        public string? Country { get; init; }

        public string? Latitude { get; init; }

        public string? Longitude { get; init; }

        public string? TimeZone { get; init; }

        public string? Currency { get; init; }

        public string?[] Cells => [Code, Name, Type, Address, City, Region, PostalCode, Country, Latitude, Longitude, TimeZone, Currency];
    }

    private static byte[] Workbook(params Row[] rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Données");
        for (var c = 0; c < Headers.Length; c++)
        {
            sheet.Cell(1, c + 1).Value = Headers[c];
        }

        for (var r = 0; r < rows.Length; r++)
        {
            var cells = rows[r].Cells;
            for (var c = 0; c < cells.Length; c++)
            {
                if (cells[c] is { } value)
                {
                    sheet.Cell(r + 2, c + 1).Value = value;
                }
            }
        }

        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    private Task<Guid> CreateWithBoundaryAsync(Guid tenant, string code) =>
        host.CreateSiteAsync(TestTokens.ForTenant(tenant, "admin-1"), OrganizationCalls.Site(code) with
        {
            Name = $"Carrière {code}",
            Address = new AddressInput("Route de Zaghouan km 12", "Zaghouan", null, "1100", "TN"),
            Location = new LocationInput(36.4029, 10.1429),
            Boundary = [Triangle],
        });

    private Task<long> CountAsync(Guid tenant) => host.ScalarAsync<long>($"SELECT count(*) FROM organization.sites WHERE tenant_id = '{tenant}'");
}
