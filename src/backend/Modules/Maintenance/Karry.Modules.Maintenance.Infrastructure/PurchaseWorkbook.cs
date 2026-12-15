using ClosedXML.Excel;
using Karry.Modules.Maintenance.Application;

namespace Karry.Modules.Maintenance.Infrastructure;

/// <summary>The request as one sheet. A text is written as text, never as a formula; a number or a date as itself.</summary>
internal sealed class PurchaseWorkbook : IPurchaseWorkbook
{
    private static readonly string[] French =
        ["Pièce", "Références", "Quantité", "Fournisseur", "Engin", "Emplacement", "Site", "Commander avant le", "Jours restants"];

    private static readonly string[] English =
        ["Part", "Part numbers", "Quantity", "Supplier", "Machine", "Position", "Site", "Order by", "Days left"];

    public byte[] Write(IReadOnlyList<PurchaseLine> lines, string? language)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var english = language == "en";
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(english ? "Purchase request" : "Demande d'achat");
        var headings = english ? English : French;
        for (var column = 0; column < headings.Length; column++)
        {
            sheet.Cell(1, column + 1).Value = headings[column];
        }

        for (var row = 0; row < lines.Count; row++)
        {
            var values = CellsOf(lines[row]);
            for (var column = 0; column < values.Length; column++)
            {
                sheet.Cell(row + 2, column + 1).Value = values[column];
            }
        }

        sheet.Row(1).Style.Font.Bold = true;
        sheet.Columns().AdjustToContents();
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static XLCellValue[] CellsOf(PurchaseLine line) =>
    [
        line.PartName, line.PartNumbers, 1, line.Supplier, line.Machine, line.Position, line.Site,
        line.OrderBy.ToDateTime(TimeOnly.MinValue), line.DaysLeft,
    ];
}
