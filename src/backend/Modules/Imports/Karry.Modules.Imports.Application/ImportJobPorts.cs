using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Storage;
using Karry.Modules.Imports.Domain;

namespace Karry.Modules.Imports.Application;

/// <summary>Which issues to read: of a severity (null: all), after a sequence, at most so many.</summary>
public sealed record IssueSlice(string? Severity, int After, int Take);

public interface IImportJobStore
{
    void Add(ImportJob job);

    Task<ImportJob?> FindAsync(ImportJobId id, CancellationToken cancellationToken);

    /// <summary>Newest first; <paramref name="before"/> is the ID of the last job of the previous page.</summary>
    Task<IReadOnlyList<ImportJob>> ListAsync(Guid? before, int take, CancellationToken cancellationToken);

    /// <summary>Replaces the job's issues and preview with those of the last validation.</summary>
    Task ReplaceReportAsync(ImportJob job, IReadOnlyList<ImportIssue> issues, IReadOnlyList<ImportRowPlan> plans, CancellationToken cancellationToken);

    /// <summary>Issues in file order after the slice's sequence; only errors or warnings when the slice names a severity.</summary>
    Task<IReadOnlyList<ImportJobIssue>> IssuesAsync(ImportJobId id, IssueSlice slice, CancellationToken cancellationToken);

    /// <summary>The preview in row order after the row <paramref name="after"/>.</summary>
    Task<IReadOnlyList<ImportJobRow>> RowsAsync(ImportJobId id, int after, int take, CancellationToken cancellationToken);

    /// <summary>Jobs of the current tenant whose original file is still stored and was uploaded before <paramref name="before"/>.</summary>
    Task<IReadOnlyList<ImportJob>> FilesUploadedBeforeAsync(DateTimeOffset before, int take, CancellationToken cancellationToken);

    Task SaveAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Malware scanning of uploaded files (ADR-0027 §6). Production plugs ClamAV in; where no scanner is configured,
/// <see cref="NoFileScanner"/> accepts every file and the job records <c>none</c>.
/// </summary>
public interface IFileScanner
{
    /// <summary>Recorded on the job and in the ledger.</summary>
    string Name { get; }

    Task<bool> IsCleanAsync(byte[] file, CancellationToken cancellationToken);
}

public sealed class NoFileScanner : IFileScanner
{
    public string Name => "none";

    public Task<bool> IsCleanAsync(byte[] file, CancellationToken cancellationToken) => Task.FromResult(true);
}

/// <summary>Where a job's original file is kept (ADR-0027 §9), and for how long.</summary>
public static class ImportFiles
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public static readonly TimeSpan Retention = TimeSpan.FromDays(90);

    public static string Key(ImportJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return ObjectKeys.ForTenant(job.TenantId.Value, "imports", $"{job.Id}/original.xlsx");
    }
}
