using ClosedXML.Excel;

namespace Karry.Modules.Imports.Tests;

/// <summary>Makes the Excel files the suite sends.</summary>
internal static class ImportsWorkbook
{
    /// <summary>A file of three columns; null: an empty cell.</summary>
    public static byte[] Workbook((string, string, string?) headers, params (string?, string?, string?)[] rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Data");
        string?[][] lines = [[headers.Item1, headers.Item2, headers.Item3], .. rows.Select(r => new[] { r.Item1, r.Item2, r.Item3 })];
        for (var r = 0; r < lines.Length; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                if (lines[r][c] is { } value)
                {
                    sheet.Cell(r + 1, c + 1).Value = value;
                }
            }
        }

        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }
}
