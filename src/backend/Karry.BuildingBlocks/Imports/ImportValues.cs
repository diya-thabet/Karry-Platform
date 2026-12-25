using System.Globalization;

namespace Karry.BuildingBlocks.Imports;

/// <summary>Reading typed values from import cells: invariant text as the reader writes it, also a decimal comma.</summary>
public static class ImportValues
{
    public static bool TryDecimal(string? text, out decimal value) =>
        decimal.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

    public static bool TryInteger(string? text, out int value) =>
        int.TryParse(text?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

    /// <summary>An ISO date (<c>2026-03-01</c>, as the reader writes Excel dates) or a day-first date (<c>01/03/2026</c>).</summary>
    public static bool TryDate(string? text, out DateOnly value) =>
        DateOnly.TryParseExact(text?.Trim(), ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
}
