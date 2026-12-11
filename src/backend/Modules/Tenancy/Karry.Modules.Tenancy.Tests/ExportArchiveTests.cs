using System.IO.Compression;
using System.Text;
using Karry.Modules.Tenancy.Application;

namespace Karry.Modules.Tenancy.Tests;

[Trait("Story", "US-P3-OPS-04")]
public sealed class ExportArchiveTests
{
    [Fact]
    public void A_table_opens_in_a_spreadsheet_and_never_runs_a_formula()
    {
        var table = new ExportCsv("sales.customers");
        string[] tags = ["a", "b"];
        table.Header(["name", "balance", "tags", "blocked_at", "hash", "day"]);
        table.Row(["=HYPERLINK(\"x\")", -12.50m, tags, DBNull.Value, new byte[] { 0xAB }, new DateOnly(2026, 12, 11)]);
        table.Row(["Béton; ‏خرسانة", 3, Array.Empty<string>(), new DateTime(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc), null, null]);

        var bytes = table.ToBytes();

        bytes[..3].Should().Equal(0xEF, 0xBB, 0xBF);
        Encoding.UTF8.GetString(bytes[3..]).Should().Be(
            "name;balance;tags;blocked_at;hash;day\r\n"
            + "\"'=HYPERLINK(\"\"x\"\")\";-12.50;a | b;;ab;2026-12-11\r\n"
            + "\"Béton; ‏خرسانة\";3;;2026-12-11T08:00:00.0000000Z;;\r\n");
        table.Rows.Should().Be(2);
    }

    [Fact]
    public void The_zip_lists_each_table_with_its_rows_and_hash()
    {
        var table = new ExportCsv("fuel.dips");
        table.Header(["id"]);
        table.Row([1]);

        using var zip = new ZipArchive(new MemoryStream(ExportArchive.Zip([table])));

        zip.Entries.Select(e => e.FullName).Should().Equal("tables/fuel.dips.csv", "manifest.csv");
        using var manifest = new StreamReader(zip.GetEntry("manifest.csv")!.Open());
        manifest.ReadToEnd().Should().MatchRegex("file;rows;sha256\r\ntables/fuel.dips.csv;1;[0-9a-f]{64}\r\n");
    }

    [Fact]
    public void A_requester_who_cannot_read_a_field_gets_no_column_that_carries_it()
    {
        var prices = ExportManifest.For(["sales.prices.unit-price"]);

        prices.Single(t => t.Name == "weighbridge.scale_tickets").Columns.Split(' ').Should().NotContain(["amount", "sale"]).And.Contain("net_kg");
        prices.Single(t => t.Name == "audit.ledger_entries").Columns.Split(' ').Should().NotContain("payload").And.Contain("entry_hash");
        prices.Single(t => t.Name == "sales.customers").Columns.Split(' ').Should().Contain("credit_limit");
        ExportManifest.For([]).Should().BeEquivalentTo(ExportManifest.Tables);
    }
}
