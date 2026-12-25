using ClosedXML.Excel;
using Karry.BuildingBlocks.Imports;
using Karry.Modules.Imports.Application;

namespace Karry.Modules.Imports.Infrastructure;

/// <summary>
/// A kind's template (US-P1-ORG-03 AC1, ADR-0027 §8): the data sheet first (headers in the chosen language, required ones
/// marked <c>*</c>, text columns formatted as text so Excel keeps codes as typed, drop-downs from the lists), then the
/// instructions (each column, whether it is required, an example, its list) and the hidden lists. Every text we write
/// goes through <see cref="SpreadsheetText.Neutralise"/>, since the lists carry the company's own values.
/// </summary>
public sealed class TemplateWriter : ITemplateWriter
{
    private static readonly Dictionary<string, string[]> Words = new(StringComparer.Ordinal)
    {
        ["fr"] = ["Données", "Instructions", "Listes", "Colonne", "Obligatoire", "Exemple", "Valeurs", "oui", "non", "liste déroulante"],
        ["en"] = ["Data", "Instructions", "Lists", "Column", "Required", "Example", "Values", "yes", "no", "drop-down list"],
    };

    public byte[] Write(IReadOnlyList<ImportColumn> columns, string language, IReadOnlyDictionary<string, IReadOnlyList<string>> lists)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(lists);
        var words = Words[language];
        using var workbook = new XLWorkbook();
        var sheets = new Sheets(workbook.AddWorksheet(words[0]), workbook.AddWorksheet(words[1]), words);
        var ranges = WriteLists(workbook.AddWorksheet(words[2]), lists);
        WriteHeadings(sheets);
        for (var index = 0; index < columns.Count; index++)
        {
            var column = columns[index];
            var header = column.HeaderIn(language);
            var range = column.List is null ? null : ranges.GetValueOrDefault(column.List);
            WriteColumn(sheets.Data, index + 1, column, header);
            if (range is not null)
            {
                OfferList(sheets.Data, index + 1, range);
            }

            Explain(sheets, index + 2, [header, column.Required ? words[7] : words[8], column.Example, range is null ? null : words[9]]);
        }

        Dress(sheets, columns.Count);
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    /// <summary>The sheet to fill in, the one that explains it, and the words of the language.</summary>
    private sealed record Sheets(IXLWorksheet Data, IXLWorksheet Instructions, string[] Words);

    /// <summary>The lists on their hidden sheet, one per column; the cells of each, by name.</summary>
    private static Dictionary<string, IXLRange> WriteLists(IXLWorksheet sheet, IReadOnlyDictionary<string, IReadOnlyList<string>> lists)
    {
        sheet.Visibility = XLWorksheetVisibility.Hidden;
        var ranges = new Dictionary<string, IXLRange>(StringComparer.Ordinal);
        var column = 1;
        foreach (var (name, values) in lists.Where(l => l.Value.Count > 0).OrderBy(l => l.Key, StringComparer.Ordinal))
        {
            sheet.Cell(1, column).Value = SpreadsheetText.Neutralise(name);
            for (var i = 0; i < values.Count; i++)
            {
                sheet.Cell(i + 2, column).Value = SpreadsheetText.Neutralise(values[i]);
            }

            ranges[name] = sheet.Range(2, column, values.Count + 1, column);
            column++;
        }

        return ranges;
    }

    private static void WriteHeadings(Sheets sheets)
    {
        for (var i = 1; i <= 4; i++)
        {
            sheets.Instructions.Cell(1, i).Value = sheets.Words[i + 2];
        }

        sheets.Instructions.Row(1).Style.Font.Bold = true;
    }

    /// <summary>A column to fill in: its header and the format of its cells.</summary>
    private static void WriteColumn(IXLWorksheet data, int number, ImportColumn column, string header)
    {
        data.Cell(1, number).Value = SpreadsheetText.Neutralise(column.Required ? $"{header} *" : header);
        Body(data, number).Style.NumberFormat.Format = column.Type switch
        {
            ImportColumnType.Text => "@",
            ImportColumnType.Date => "yyyy-mm-dd",
            _ => "General",
        };
        data.Column(number).Width = Math.Max(14, header.Length + 4);
    }

    /// <summary>A drop-down of the list. A warning, not a block: a value missing from it (a site created later) can still be typed.</summary>
    private static void OfferList(IXLWorksheet data, int number, IXLRange list)
    {
        var validation = Body(data, number).CreateDataValidation();
        validation.List(list, true);
        validation.ErrorStyle = XLErrorStyle.Warning;
    }

    private static IXLRange Body(IXLWorksheet data, int number) => data.Range(2, number, ImportErrors.MaxRows + 1, number);

    /// <summary>A line of the instructions: the column, whether it is required, an example, whether it has a list.</summary>
    private static void Explain(Sheets sheets, int row, string?[] cells)
    {
        for (var i = 0; i < cells.Length; i++)
        {
            sheets.Instructions.Cell(row, i + 1).Value = SpreadsheetText.Neutralise(cells[i]);
        }
    }

    private static void Dress(Sheets sheets, int columns)
    {
        var (data, instructions, _) = sheets;
        var headers = data.Range(1, 1, 1, Math.Max(1, columns));
        headers.Style.Font.Bold = true;
        headers.Style.Fill.BackgroundColor = XLColor.FromHtml("#DCE6F1");
        data.SheetView.FreezeRows(1);
        instructions.Column(1).Width = 30;
        instructions.Column(2).Width = 14;
        instructions.Column(3).Width = 30;
        instructions.Column(4).Width = 20;
        data.SetTabActive();
    }
}
