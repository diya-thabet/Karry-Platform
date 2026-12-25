using System.Globalization;

namespace Karry.BuildingBlocks.Imports;

/// <summary>Problem codes every kind uses for the cells themselves; a kind's own rules use its module's codes.</summary>
public static class ImportCodes
{
    /// <summary>A required cell is empty.</summary>
    public const string ValueRequired = "imports.value_required";

    /// <summary>The same key on two rows (args: <c>key</c>, <c>rows</c>): an error on each of them.</summary>
    public const string KeyDuplicate = "imports.key_duplicate";

    public const string NumberInvalid = "imports.number_invalid";

    public const string DateInvalid = "imports.date_invalid";

    /// <summary>Someone changed the same data while the file was committed: nothing was written, validate again.</summary>
    public const string DataChanged = "imports.data_changed";

    /// <summary>An error on every row whose key appears more than once, naming the other rows.</summary>
    public static IEnumerable<ImportIssue> Duplicates(IEnumerable<ImportRow> rows, string column, Func<ImportRow, string?> key)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(key);
        return rows.Select(row => (Row: row, Key: key(row))).Where(r => r.Key is not null).GroupBy(r => r.Key!, StringComparer.Ordinal).Where(g => g.Count() > 1)
            .SelectMany(g => g.Select(r => ImportIssue.Error(r.Row, column, KeyDuplicate, new Dictionary<string, string>
            {
                ["key"] = g.Key,
                ["rows"] = string.Join(", ", g.Select(o => o.Row.Number.ToString(CultureInfo.InvariantCulture))),
            })));
    }
}
