namespace Karry.BuildingBlocks.Api;

/// <summary>
/// A text cell of a CSV file that a spreadsheet never runs: a value starting with a formula sign, a tab or a carriage
/// return gets a leading apostrophe, and one holding a separator, a quote or a new line is quoted. Numbers are not text:
/// write them as they are, or a negative one would get the apostrophe.
/// </summary>
public static class CsvText
{
    public const string ContentType = "text/csv; charset=utf-8";

    public const char Separator = ';';

    public static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            value = "'" + value;
        }

        return value.IndexOfAny([Separator, '"', '\r', '\n', ',']) >= 0 ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : value;
    }
}
