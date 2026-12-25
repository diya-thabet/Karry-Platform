using ClosedXML.Excel;

namespace Karry.Modules.Materials.Tests;

/// <summary>A row of the import file as it is typed; null: an empty cell.</summary>
internal sealed record MaterialCells(string? Code, string? Name, string? Kind, string? Bank, string? Loose, string? Compacted, string? Moisture, string? From);

/// <summary>Makes the Excel files a company imports its materials from.</summary>
internal static class MaterialsWorkbook
{
    private static readonly string[] Headers =
        ["Code", "Name", "Kind", "Bank density (t/m³)", "Loose density (t/m³)", "Compacted density (t/m³)", "Moisture (fraction)", "Densities from"];

    /// <summary>A row without any fault.</summary>
    public static MaterialCells GravelRow(string code) => new(code, $"Gravier {code}", "product", "2.65", "1.6", null, "0.03", null);

    public static byte[] Workbook(params MaterialCells[] rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Data");
        for (var c = 0; c < Headers.Length; c++)
        {
            sheet.Cell(1, c + 1).Value = Headers[c];
        }

        for (var r = 0; r < rows.Length; r++)
        {
            var cells = CellsOf(rows[r]);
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

    private static string?[] CellsOf(MaterialCells row) => [row.Code, row.Name, row.Kind, row.Bank, row.Loose, row.Compacted, row.Moisture, row.From];
}
