namespace Karry.BuildingBlocks.Imports;

/// <summary>A cell as read: its reference (<c>C14</c>) and its value as text (numbers invariant, dates ISO), null when empty.</summary>
public sealed record ImportCell(string Reference, string? Text);

/// <summary>A data row of a file: its row number in the sheet and its cells by column key (missing optional columns are absent).</summary>
public sealed record ImportRow(int Number, IReadOnlyDictionary<string, ImportCell> Cells)
{
    public string? this[string column] => Cells.TryGetValue(column, out var cell) ? cell.Text : null;

    /// <summary>The cell reference of a column on this row, also for an empty cell (for issues).</summary>
    public string? Reference(string column) => Cells.TryGetValue(column, out var cell) ? cell.Reference : null;
}

/// <summary>What a commit would do with a row (the preview): create, update or leave it as it is.</summary>
public enum ImportAction
{
    Create = 1,
    Update = 2,
    Unchanged = 3,
}

public sealed record ImportRowPlan(int Row, string Key, ImportAction Action);

/// <summary>The issues of a file and, for each row without an error, what a commit would do.</summary>
public sealed record ImportValidation(IReadOnlyList<ImportIssue> Issues, IReadOnlyList<ImportRowPlan> Plans)
{
    public bool HasErrors => Issues.Any(issue => issue.Severity == ImportSeverity.Error);
}

/// <summary>
/// A commit: the validation made inside the transaction and, when it had no error, what was written. With an error,
/// nothing was written (all or nothing per file, US-P1-ORG-03 AC3).
/// </summary>
public sealed record ImportCommit(ImportValidation Validation, int Created, int Updated, int Unchanged)
{
    public bool Committed => !Validation.HasErrors;
}

/// <summary>The end of a commit, for the targets: the counts of what was written, or nothing and <c>imports.data_changed</c>.</summary>
public static class ImportCommits
{
    /// <summary>Everything planned was written: the counts come from the plans.</summary>
    public static ImportCommit Of(ImportValidation validation)
    {
        ArgumentNullException.ThrowIfNull(validation);
        return new ImportCommit(
            validation,
            validation.Plans.Count(p => p.Action == ImportAction.Create),
            validation.Plans.Count(p => p.Action == ImportAction.Update),
            validation.Plans.Count(p => p.Action == ImportAction.Unchanged));
    }

    /// <summary>The save failed on a concurrent change (a code taken, a row changed meanwhile): nothing was written.</summary>
    public static ImportCommit DataChanged(ImportValidation validation)
    {
        ArgumentNullException.ThrowIfNull(validation);
        return new ImportCommit(validation with { Issues = [.. validation.Issues, new ImportIssue { Row = 0, Code = ImportCodes.DataChanged, Severity = ImportSeverity.Error }] }, 0, 0, 0);
    }
}

/// <summary>
/// One kind of import (ADR-0027), implemented by the module that owns the data with its own operations, so imported
/// rows follow the same rules and reach the ledger the same way as through the API. Runs in a scope where the tenant
/// and the requester's access are set.
/// </summary>
public interface IImportTarget
{
    /// <summary><c>sites</c>, <c>assets</c>, <c>meters</c>, <c>materials</c>, <c>users</c>, <c>customers</c>, <c>products</c> or <c>components</c>.</summary>
    string Kind { get; }

    /// <summary>The permission the requester needs besides <c>imports.files.manage</c>.</summary>
    string Permission { get; }

    IReadOnlyList<ImportColumn> Columns { get; }

    /// <summary>The values of the template's drop-down lists, by list name (e.g. the company's site codes).</summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ListsAsync(CancellationToken cancellationToken);

    /// <summary>Checks every row without writing anything; also reports keys that appear twice.</summary>
    Task<ImportValidation> ValidateAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken);

    /// <summary>Validates again and writes every row in one transaction, or nothing when an error remains.</summary>
    Task<ImportCommit> CommitAsync(IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken);
}
