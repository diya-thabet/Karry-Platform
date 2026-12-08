using ClosedXML.Excel;
using Karry.Modules.Weighbridge.Application;

namespace Karry.Modules.Weighbridge.Infrastructure;

/// <summary>The ticket export as one sheet. A text is written as text, never as a formula; a number as a number.</summary>
internal sealed class TicketWorkbook : ITicketWorkbook
{
    public byte[] Write(ExportTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("tickets");
        for (var column = 0; column < table.Columns.Count; column++)
        {
            sheet.Cell(1, column + 1).Value = table.Columns[column];
            for (var row = 0; row < table.Rows.Count; row++)
            {
                sheet.Cell(row + 2, column + 1).Value = table.Rows[row][column] is decimal number ? number : (string?)table.Rows[row][column] ?? string.Empty;
            }
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }
}
