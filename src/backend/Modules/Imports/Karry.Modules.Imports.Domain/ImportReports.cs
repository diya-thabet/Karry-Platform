using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Imports.Domain;

/// <summary>
/// A problem of a job's file as last validated (US-P1-ORG-03 AC2): row (0 for the file, 1 for the headers), column key,
/// cell, code, <c>error</c> or <c>warning</c>, arguments. Replaced at each validation.
/// </summary>
public sealed class ImportJobIssue(TenantId tenantId, ImportJobId jobId, int sequence, int row, string? column, string? cell, string code, string severity,
    IReadOnlyDictionary<string, string>? args) : ITenantOwned
{
    public const string Error = "error";
    public const string Warning = "warning";

    public TenantId TenantId { get; private set; } = tenantId;

    public ImportJobId JobId { get; private set; } = jobId;

    /// <summary>Order within the job (rows first, then columns), the paging key.</summary>
    public int Sequence { get; private set; } = sequence;

    public int Row { get; private set; } = row;

    public string? Column { get; private set; } = column;

    public string? Cell { get; private set; } = cell;

    public string Code { get; private set; } = code;

    public string Severity { get; private set; } = severity;

    public IReadOnlyDictionary<string, string>? Args { get; private set; } = args;
}

/// <summary>The preview of a row without an error (US-P1-ORG-03 AC3): its key and what a commit would do (<c>create</c>, <c>update</c>, <c>unchanged</c>).</summary>
public sealed class ImportJobRow(TenantId tenantId, ImportJobId jobId, int row, string key, string action) : ITenantOwned
{
    public TenantId TenantId { get; private set; } = tenantId;

    public ImportJobId JobId { get; private set; } = jobId;

    public int Row { get; private set; } = row;

    public string Key { get; private set; } = key;

    public string Action { get; private set; } = action;
}
