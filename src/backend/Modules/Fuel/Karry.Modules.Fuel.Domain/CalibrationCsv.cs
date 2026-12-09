using System.Globalization;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Fuel.Domain;

/// <summary>
/// A calibration table as a spreadsheet saves it (US-P3-FUEL-01 AC1): one point a line, the dip in cm then the litres.
/// With <c>;</c> or a tab between them, a decimal comma and spaces between thousands are read (French spreadsheets);
/// with a comma between them, the numbers use a dot. A first line that is not two numbers is the heading.
/// </summary>
public static class CalibrationCsv
{
    public static readonly Error Empty = Error.Validation("fuel.calibration_csv_empty", "The file has no calibration points.");

    /// <summary>The spaces a spreadsheet puts between thousands: plain, no-break and narrow no-break.</summary>
    private static readonly char[] Spaces = [' ', ' ', ' '];

    public static Result<CalibrationTable> Read(string? text)
    {
        var lines = (text ?? string.Empty).TrimStart('﻿').Split('\n')
            .Select((line, index) => (Number: index + 1, Text: line.Trim()))
            .Where(line => line.Text.Length > 0)
            .Take(CalibrationTable.MaxPoints + 2)
            .ToList();
        var points = new List<CalibrationPoint>(lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            if (Point(lines[i].Text) is { } point)
            {
                points.Add(point);
            }
            else if (i > 0)
            {
                return Error.Validation("fuel.calibration_csv_line", "A line is a dip in cm and the litres.").With("line", lines[i].Number);
            }
        }

        return points.Count == 0 ? Empty : CalibrationTable.From(points);
    }

    private static CalibrationPoint? Point(string line)
    {
        var separated = line.Contains(';', StringComparison.Ordinal) || line.Contains('\t', StringComparison.Ordinal);
        var cells = separated ? [.. line.Split(';', '\t').Select(Localised)] : line.Split(',');
        return cells.Length == 2 && TryNumber(cells[0], out var dip) && TryNumber(cells[1], out var litres)
            ? new CalibrationPoint(dip, litres)
            : null;
    }

    private static string Localised(string cell) => string.Concat(cell.Split(Spaces)).Replace(',', '.');

    private static bool TryNumber(string cell, out decimal value) =>
        decimal.TryParse(cell.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
}
