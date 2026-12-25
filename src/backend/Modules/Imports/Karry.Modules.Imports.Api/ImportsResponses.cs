using Karry.Modules.Imports.Domain;

namespace Karry.Modules.Imports.Api;

/// <summary>
/// An import: <c>status</c> is <c>validating</c>, <c>validated</c>, <c>committing</c>, <c>committed</c> or
/// <c>discarded</c>; the counts are those of the last validation, and of the commit once committed.
/// </summary>
public sealed record ImportResponse(
    Guid Id, string Kind, string FileName, long Size, string Sha256, string Status, int Rows, int Errors, int Warnings, int Created, int Updated, int Unchanged,
    string? Scanner, DateTimeOffset UploadedAt, DateTimeOffset ChangedAt, bool FileKept);

public sealed record ImportListResponse(IReadOnlyList<ImportResponse> Items, string? NextCursor);

/// <summary>A problem: <c>row</c> 0 is the file itself, 1 the headers; <c>severity</c> is <c>error</c> (blocks the commit) or <c>warning</c>.</summary>
public sealed record ImportIssueResponse(int Row, string? Column, string? Cell, string Code, string Severity, IReadOnlyDictionary<string, string>? Args);

public sealed record ImportIssueListResponse(IReadOnlyList<ImportIssueResponse> Items, string? NextCursor);

/// <summary>A row of the preview: <c>action</c> is <c>create</c>, <c>update</c> or <c>unchanged</c>.</summary>
public sealed record ImportRowResponse(int Row, string Key, string Action);

public sealed record ImportRowListResponse(IReadOnlyList<ImportRowResponse> Items, string? NextCursor);

internal static class ImportResponses
{
    public static ImportResponse Of(ImportJob job) =>
        new(job.Id.Value, job.Kind, job.FileName, job.Size, job.Sha256, job.Status.ToString().ToLowerInvariant(), job.Rows, job.Errors, job.Warnings,
            job.Created, job.Updated, job.Unchanged, job.Scanner, job.UploadedAt, job.ChangedAt, job.FileDeletedAt is null);

    public static ImportIssueResponse Of(ImportJobIssue issue) => new(issue.Row, issue.Column, issue.Cell, issue.Code, issue.Severity, issue.Args);
}
