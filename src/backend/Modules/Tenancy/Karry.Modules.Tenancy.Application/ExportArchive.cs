using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Karry.BuildingBlocks.Api;

namespace Karry.Modules.Tenancy.Application;

/// <summary>
/// One table as CSV for a spreadsheet: UTF-8 with a byte order mark, <c>;</c> between cells, CRLF lines, RFC 4180
/// quoting, and text that would be a formula neutralised (<see cref="CsvText"/>). Numbers and times are written in the
/// invariant form.
/// </summary>
public sealed class ExportCsv(string table)
{
    private readonly StringBuilder text = new();

    public string Table => table;

    public int Rows { get; private set; }

    public void Header(IEnumerable<string> columns) => Line(columns);

    public void Row(IEnumerable<object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        Line(values.Select(Cell));
        Rows++;
    }

    public byte[] ToBytes() => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];

    private static string Cell(object? value) => value switch
    {
        null or DBNull => string.Empty,
        string words => CsvText.Cell(words),
        string[] list => CsvText.Cell(string.Join(" | ", list)),
        byte[] bytes => Convert.ToHexStringLower(bytes),
        _ => Plain(value),
    };

    /// <summary>Numbers, times and IDs, written as they are: a negative number must not get the formula apostrophe.</summary>
    private static string Plain(object value) => value switch
    {
        DateTime time => time.ToString("O", CultureInfo.InvariantCulture),
        DateOnly day => day.ToString("O", CultureInfo.InvariantCulture),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => CsvText.Cell(value.ToString()),
    };

    private void Line(IEnumerable<string> cells) => text.AppendJoin(CsvText.Separator, cells).Append("\r\n");
}

/// <summary>
/// The ZIP a company downloads: one CSV per table under <c>tables/</c>, and <c>manifest.csv</c> naming each with its
/// number of rows and SHA-256, so a copy can be checked later.
/// </summary>
public static class ExportArchive
{
    public const string ContentType = "application/zip";

    public static byte[] Zip(IReadOnlyList<ExportCsv> tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        var manifest = new ExportCsv("manifest");
        manifest.Header(["file", "rows", "sha256"]);
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var table in tables)
            {
                var content = table.ToBytes();
                var file = $"tables/{table.Table}.csv";
                Add(zip, file, content);
                manifest.Row([file, table.Rows, Convert.ToHexStringLower(SHA256.HashData(content))]);
            }

            Add(zip, "manifest.csv", manifest.ToBytes());
        }

        return buffer.ToArray();
    }

    private static void Add(ZipArchive zip, string name, byte[] content)
    {
        using var entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        entry.Write(content);
    }
}
