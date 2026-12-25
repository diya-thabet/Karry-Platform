using System.Globalization;

namespace Karry.BuildingBlocks.Imports;

public enum ImportSeverity
{
    Error = 1,
    Warning = 2,
}

/// <summary>
/// A problem found in a file (US-P1-ORG-03 AC2): the row (0 for the file itself), the column key and cell when known, a
/// problem code the apps translate, and its arguments. Any error blocks the commit; warnings do not.
/// </summary>
public sealed record ImportIssue
{
    public required int Row { get; init; }

    public string? Column { get; init; }

    public string? Cell { get; init; }

    public required string Code { get; init; }

    public required ImportSeverity Severity { get; init; }

    public IReadOnlyDictionary<string, string>? Args { get; init; }

    public static ImportIssue Error(ImportRow row, string column, string code, IReadOnlyDictionary<string, string>? args = null)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new() { Row = row.Number, Column = column, Cell = row.Reference(column), Code = code, Severity = ImportSeverity.Error, Args = args };
    }

    public static ImportIssue Warning(ImportRow row, string column, string code, IReadOnlyDictionary<string, string>? args = null)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new() { Row = row.Number, Column = column, Cell = row.Reference(column), Code = code, Severity = ImportSeverity.Warning, Args = args };
    }

    /// <summary>A module's own validation error on a cell: same code and arguments as through the API.</summary>
    public static ImportIssue Error(ImportRow row, string column, SharedKernel.Results.Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return Error(row, column, error.Code, ArgsOf(error));
    }

    /// <summary>A problem of the whole file (row 0), such as a plan limit.</summary>
    public static ImportIssue ForFile(SharedKernel.Results.Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new() { Row = 0, Code = error.Code, Severity = ImportSeverity.Error, Args = ArgsOf(error) };
    }

    private static Dictionary<string, string>? ArgsOf(SharedKernel.Results.Error error) =>
        error.Extensions.Count == 0
            ? null
            : error.Extensions.ToDictionary(e => e.Key, e => Convert.ToString(e.Value, CultureInfo.InvariantCulture) ?? string.Empty, StringComparer.Ordinal);
}
