using System.Globalization;
using System.Security.Cryptography;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Storage;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Imports.Domain;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Imports.Application;

/// <summary>Errors of import jobs (problem codes the apps translate), besides those of <see cref="ImportJobErrors"/>.</summary>
public static class ImportJobProblems
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    public static readonly Error NotFound = Error.NotFound("imports.job_not_found", "There is no such import.");

    public static readonly Error LimitInvalid = Error.Validation("imports.limit_invalid", $"limit is 1 to {MaxLimit}.");

    public static readonly Error CursorInvalid = Error.Validation("imports.cursor_invalid", "cursor is the nextCursor of the previous page.");

    public static readonly Error SeverityInvalid = Error.Validation("imports.severity_invalid", "severity is error or warning.");

    public static readonly Error FileMissing = Error.Validation("imports.file_missing", "Choose an Excel file to upload.");

    public static readonly Error StorageUnavailable = Error.BusinessRule("imports.storage_unavailable", "File storage is not configured on this server.");

    // File-level issues the worker records (row 0): the file is gone (retention), was refused by the scanner, or the
    // requester no longer holds the rights the import needs.
    public const string FileDeleted = "imports.file_deleted";
    public const string FileInfected = "imports.file_infected";
}

/// <summary>A search of an import's issues as it is asked for: errors or warnings only, and which page.</summary>
public sealed record IssueSearch(string? Severity, string? Cursor, int? Limit);

public sealed record ImportPage<T>(IReadOnlyList<T> Items, string? NextCursor);

/// <summary>
/// Import jobs as the API sees them (US-P1-ORG-03 AC2–AC5, ADR-0027 §4): upload (the file is checked, stored and queued
/// for validation), the report and preview, commit and discard. The work itself is done by <see cref="ImportRunner"/>.
/// </summary>
public sealed class ImportJobOperations(
    ImportTargets targets, IWorkbookReader reader, IObjectStore files, IImportJobStore store, ICallerAccess caller, ITenantContext tenant, TimeProvider clock)
{
    private TenantId Tenant => tenant.Current ?? throw new InvalidOperationException("Import jobs need a tenant.");

    public async Task<Result<ImportJob>> UploadAsync(string? kind, string? fileName, byte[]? content, CancellationToken cancellationToken)
    {
        var target = targets.Find(kind);
        if (Refusal(target, content) is { } refused)
        {
            return refused;
        }

        var file = new ImportFile(target!.Kind, fileName, content!.Length, Convert.ToHexStringLower(SHA256.HashData(content)));
        var job = ImportJob.Upload(clock, Tenant, file, caller.Subject);
        if (!job.IsSuccess)
        {
            return job.Error!;
        }

        // The file first: a job is never queued without its file (a failed save leaves an object no job points to).
        await files.PutAsync(ImportFiles.Key(job.Value), content, ImportFiles.ContentType, cancellationToken).ConfigureAwait(false);
        store.Add(job.Value);
        await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        return job;
    }

    /// <summary>Why a file is not taken: its kind, the caller's rights, the file itself, or no storage to keep it.</summary>
    private Error? Refusal(IImportTarget? target, byte[]? content)
    {
        if (target is null)
        {
            return ImportErrors.KindUnknown;
        }

        if (!caller.Current.Has(target.Permission))
        {
            return ImportErrors.TargetForbidden;
        }

        if (content is null || content.Length == 0)
        {
            return ImportJobProblems.FileMissing;
        }

        return reader.Check(content).Error ?? (files.Available ? null : ImportJobProblems.StorageUnavailable);
    }

    public async Task<Result<ImportJob>> GetAsync(ImportJobId id, CancellationToken cancellationToken) =>
        await store.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } job ? job : ImportJobProblems.NotFound;

    public async Task<Result<ImportPage<ImportJob>>> ListAsync(string? cursor, int? limit, CancellationToken cancellationToken)
    {
        var paging = ImportPaging.Before(cursor, limit);
        if (!paging.IsSuccess)
        {
            return paging.Error!;
        }

        var (before, take) = paging.Value;
        var jobs = await store.ListAsync(before, take + 1, cancellationToken).ConfigureAwait(false);
        return ImportPaging.Page(jobs, take, job => job.Id.ToString());
    }

    public async Task<Result<ImportPage<ImportJobIssue>>> IssuesAsync(ImportJobId id, IssueSearch search, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);
        if (search.Severity is not (null or ImportJobIssue.Error or ImportJobIssue.Warning))
        {
            return ImportJobProblems.SeverityInvalid;
        }

        var paging = ImportPaging.Of(search.Cursor, search.Limit);
        if (!paging.IsSuccess)
        {
            return paging.Error!;
        }

        if (await store.FindAsync(id, cancellationToken).ConfigureAwait(false) is null)
        {
            return ImportJobProblems.NotFound;
        }

        var issues = await store.IssuesAsync(id, new IssueSlice(search.Severity, paging.Value.After, paging.Value.Take + 1), cancellationToken).ConfigureAwait(false);
        return ImportPaging.Page(issues, paging.Value.Take, issue => issue.Sequence.ToString(CultureInfo.InvariantCulture));
    }

    public async Task<Result<ImportPage<ImportJobRow>>> RowsAsync(ImportJobId id, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        var paging = ImportPaging.Of(cursor, limit);
        if (!paging.IsSuccess)
        {
            return paging.Error!;
        }

        if (await store.FindAsync(id, cancellationToken).ConfigureAwait(false) is null)
        {
            return ImportJobProblems.NotFound;
        }

        var rows = await store.RowsAsync(id, paging.Value.After, paging.Value.Take + 1, cancellationToken).ConfigureAwait(false);
        return ImportPaging.Page(rows, paging.Value.Take, row => row.Row.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Queues the commit; the requester needs the kind's permission now, and again when the worker commits.</summary>
    public async Task<Result<ImportJob>> CommitAsync(ImportJobId id, CancellationToken cancellationToken)
    {
        if (await store.FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } job)
        {
            return ImportJobProblems.NotFound;
        }

        if (targets.Find(job.Kind) is not { } target || !caller.Current.Has(target.Permission))
        {
            return ImportErrors.TargetForbidden;
        }

        var requested = job.RequestCommit(clock, caller.Subject);
        if (!requested.IsSuccess)
        {
            return requested.Error!;
        }

        await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        return job;
    }

    public async Task<Result<ImportJob>> DiscardAsync(ImportJobId id, CancellationToken cancellationToken)
    {
        if (await store.FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } job)
        {
            return ImportJobProblems.NotFound;
        }

        var discarded = job.Discard(clock, caller.Subject);
        if (!discarded.IsSuccess)
        {
            return discarded.Error!;
        }

        await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        return job;
    }
}
