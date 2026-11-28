using Karry.SharedKernel.Results;

namespace Karry.BuildingBlocks.Imports;

/// <summary>A column of an import file by its stable key (<c>code</c>, <c>site</c>); a key's text converts to it.</summary>
public readonly record struct ColumnKey(string Name)
{
    public static implicit operator ColumnKey(string name) => new(name);

    public static ColumnKey FromString(string name) => new(name);

    public override string ToString() => Name;
}

/// <summary>
/// Reads one row's cells (ADR-0027): an empty cell reads as nothing, a cell that does not read adds its issue on that
/// cell. The issues of the row stay here until the planner takes them.
/// </summary>
public sealed class RowReader(ImportRow row)
{
    private readonly List<ImportIssue> issues = [];

    public ImportRow Row { get; } = row ?? throw new ArgumentNullException(nameof(row));

    public IReadOnlyList<ImportIssue> Issues => issues;

    /// <summary>The cell's text, null when empty.</summary>
    public string? this[ColumnKey column] => Row[column.Name];

    /// <summary>True when a cell of this column already has an issue (a later check on it would only repeat it).</summary>
    public bool HasIssueOn(ColumnKey column) => issues.Exists(i => i.Column == column.Name);

    /// <summary>An issue on a cell: a module's own error, with its code and arguments.</summary>
    public void Add(ColumnKey column, Error error) => issues.Add(ImportIssue.Error(Row, column.Name, error));

    /// <summary>An issue on a cell when <paramref name="condition"/> holds.</summary>
    public void AddIf(bool condition, ColumnKey column, Error error)
    {
        if (condition)
        {
            Add(column, error);
        }
    }

    /// <summary>An issue on every required cell that is empty.</summary>
    public void Required(IEnumerable<ImportColumn> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        foreach (var column in columns.Where(c => c.Required && Row[c.Key] is null))
        {
            issues.Add(ImportIssue.Error(Row, column.Key, ImportCodes.ValueRequired));
        }
    }

    /// <summary>The cell checked by a module rule (a code, a name), null when empty or refused.</summary>
    public string? Text(ColumnKey column, Func<string?, Result<string>> check)
    {
        ArgumentNullException.ThrowIfNull(check);
        return Row[column.Name] is { } text ? Checked(column, check(text)) : null;
    }

    /// <summary>The cell checked by a module rule that gives a value (a meter kind), null when empty or refused.</summary>
    public TValue? Value<TValue>(ColumnKey column, Func<string, Result<TValue>> check)
        where TValue : struct
    {
        ArgumentNullException.ThrowIfNull(check);
        if (Row[column.Name] is not { } text)
        {
            return null;
        }

        var result = check(text);
        if (result.IsSuccess)
        {
            return result.Value;
        }

        Add(column, result.Error!);
        return null;
    }

    /// <summary>The cell as a whole number, null when empty or not a number.</summary>
    public int? WholeNumber(ColumnKey column) => Parsed<int>(column, (string text, out int value) => ImportValues.TryInteger(text, out value), ImportCodes.NumberInvalid);

    /// <summary>The cell as a number (a decimal comma too), null when empty or not a number.</summary>
    public decimal? Number(ColumnKey column) => Parsed<decimal>(column, (string text, out decimal value) => ImportValues.TryDecimal(text, out value), ImportCodes.NumberInvalid);

    /// <summary>The cell as a date (ISO or day first), null when empty or not a date.</summary>
    public DateOnly? Date(ColumnKey column) => Parsed<DateOnly>(column, (string text, out DateOnly value) => ImportValues.TryDate(text, out value), ImportCodes.DateInvalid);

    /// <summary>The value the cell names in <paramref name="known"/> (a site by its code), null when empty or unknown (<paramref name="unknown"/>).</summary>
    public TValue? Lookup<TValue>(ColumnKey column, IReadOnlyDictionary<string, TValue> known, Error unknown)
        where TValue : struct
    {
        ArgumentNullException.ThrowIfNull(known);
        if (Row[column.Name] is not { } text)
        {
            return null;
        }

        if (known.TryGetValue(text.Trim(), out var value))
        {
            return value;
        }

        Add(column, unknown);
        return null;
    }

    private string? Checked(ColumnKey column, Result<string> result)
    {
        if (result.IsSuccess)
        {
            return result.Value;
        }

        Add(column, result.Error!);
        return null;
    }

    private delegate bool TryParse<TValue>(string text, out TValue value);

    private TValue? Parsed<TValue>(ColumnKey column, TryParse<TValue> parse, string invalidCode)
        where TValue : struct
    {
        if (Row[column.Name] is not { } text)
        {
            return null;
        }

        if (parse(text, out var value))
        {
            return value;
        }

        issues.Add(ImportIssue.Error(Row, column.Name, invalidCode));
        return null;
    }
}

/// <summary>
/// The plan of a keyed import (ADR-0027): a key that appears twice is an error on each of its rows; every row then
/// brings its own issues; a row without any is planned (create, update, unchanged).
/// </summary>
public sealed class ImportPlanner
{
    private readonly List<ImportIssue> issues;
    private readonly HashSet<int> duplicated;
    private readonly List<ImportRowPlan> plans = [];

    public ImportPlanner(IReadOnlyList<ImportRow> rows, ColumnKey keyColumn, Func<ImportRow, string?> keyOf)
        : this(ImportCodes.Duplicates(rows, keyColumn.Name, keyOf))
    {
    }

    /// <summary>A plan whose repeated keys the import found itself (a key whose column depends on the row).</summary>
    public ImportPlanner(IEnumerable<ImportIssue> keyIssues)
    {
        ArgumentNullException.ThrowIfNull(keyIssues);
        issues = [.. keyIssues];
        duplicated = [.. issues.Select(i => i.Row)];
    }

    public ImportValidation Validation => new(issues, plans);

    /// <summary>Takes the row's issues; true when the row can be planned (no issue, key not repeated).</summary>
    public bool Accept(RowReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        issues.AddRange(reader.Issues);
        return reader.Issues.Count == 0 && !duplicated.Contains(reader.Row.Number);
    }

    /// <summary>What a commit will do with an accepted row.</summary>
    public void Plan(ImportRow row, string key, ImportAction action)
    {
        ArgumentNullException.ThrowIfNull(row);
        plans.Add(new ImportRowPlan(row.Number, key, action));
    }

    /// <summary>A change that was made or not: update or unchanged.</summary>
    public void Plan(ImportRow row, string key, bool changed) => Plan(row, key, changed ? ImportAction.Update : ImportAction.Unchanged);

    /// <summary>A row read without issue that the module's rules then refuse (a reading going back): no plan for it.</summary>
    public void Refuse(ImportRow row, ColumnKey column, Error error) => issues.Add(ImportIssue.Error(row, column.Name, error));

    /// <summary>A problem of the whole file (a plan limit).</summary>
    public void FileIssue(Error error) => issues.Add(ImportIssue.ForFile(error));
}
