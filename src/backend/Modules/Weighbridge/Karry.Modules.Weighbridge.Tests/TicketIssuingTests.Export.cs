using System.Net;
using System.Text;
using ClosedXML.Excel;
using Karry.Modules.Weighbridge.Domain;
using Karry.Testing;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>The accounting export of a site's tickets (US-P3-WB-06).</summary>
public sealed partial class TicketIssuingTests
{
    [Fact]
    [Trait("Story", "US-P3-WB-06")]
    [Trait("TestCase", "TC-P3-WB-023")]
    public async Task The_export_has_a_line_per_ticket_a_negative_one_per_reversal_and_prices_only_for_who_may_read_them()
    {
        var (quarry, first) = await TicketAsync();
        var second = await IssuedAsync(quarry, Record(quarry, TicketNumber.Final(first.Number!.Value + 1)));
        await EffectiveAsync(quarry, second);
        var path = $"/api/v1/weighbridge/tickets/export?siteId={quarry.Site}&from={Today}&to={Today}";

        var lines = await CsvAsync(path, quarry.Office);

        lines[0].Should().Be("ticket;date;time;line;truck;customer_code;customer_name;customer_tax_id;product;quantity;unit;unit_price;amount;currency");
        var cells = lines.Skip(1).Select(l => l.Split(';')).ToList();
        cells.Select(c => (c[0], c[3], c[9], c[12])).Should().BeEquivalentTo(new[]
        {
            ($"{first.Number}", "ticket", "26.480", "794.400"),
            ($"{second.Number}", "ticket", "26.480", "794.400"),
            ($"{second.Number}", "reversal", "-26.480", "-794.400"),
        }, options => options.WithoutStrictOrdering(), "a negative number is a number, not escaped text");

        var unpriced = await CsvAsync(path, new Office(TestTokens.ForTenant(quarry.Tenant, WeighbridgeHost.SiteManager)));
        unpriced[0].Should().EndWith(";quantity;unit", "without the right to read prices the columns are not there at all");
        unpriced.Should().NotContain(l => l.Contains("794", StringComparison.Ordinal));

        using var workbook = new XLWorkbook(new MemoryStream(await (await host.SendAsync(ApiCall.Get(path + "&format=xlsx") with { Token = quarry.Office.Token })).Content.ReadAsByteArrayAsync(Ct)));
        var sheet = workbook.Worksheet("tickets");
        sheet.RowsUsed().Count().Should().Be(4);
        sheet.Column(13).CellsUsed().Skip(1).Sum(c => c.GetValue<decimal>()).Should().Be(794.40m, "the file totals what was delivered");
    }

    [Fact]
    [Trait("Story", "US-P3-WB-06")]
    public async Task An_export_is_of_a_known_site_and_at_most_92_days()
    {
        var (quarry, _) = await TicketAsync();
        var export = "/api/v1/weighbridge/tickets/export";

        (await host.SendAsync(ApiCall.Get($"{export}?siteId={Guid.CreateVersion7()}") with { Token = quarry.Office.Token })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await host.SendAsync(ApiCall.Get($"{export}?siteId={quarry.Site}") with { Token = quarry.Office.Token })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await host.SendAsync(ApiCall.Get($"{export}?siteId={quarry.Site}&from=2026-01-01&to=2026-04-02") with { Token = quarry.Office.Token })).StatusCode.Should().Be(HttpStatusCode.OK, "92 days");
        (await host.SendAsync(ApiCall.Get($"{export}?siteId={quarry.Site}&from=2026-01-01&to=2026-04-03") with { Token = quarry.Office.Token })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private async Task<string[]> CsvAsync(string path, Office office)
    {
        var response = await host.SendAsync(ApiCall.Get(path) with { Token = office.Token });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var text = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(Ct)).TrimStart('﻿');
        return text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    }
}
