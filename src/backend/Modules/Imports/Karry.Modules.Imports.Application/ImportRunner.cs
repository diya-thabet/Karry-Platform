using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Imports;
using Karry.BuildingBlocks.Outbox;
using Karry.BuildingBlocks.Storage;
using Karry.Modules.Imports.Domain;
using Microsoft.Extensions.Logging;

namespace Karry.Modules.Imports.Application;

/// <summary>
/// The worker side of a job (ADR-0027 §4), run by the module's outbox in the job's tenant: validates an uploaded file,
/// and commits it when asked. It acts with the access the requester holds now (rights removed since the upload stop the
/// job), never writes business data while validating, and records every problem as an issue rather than failing:
/// a delivery that throws is retried, so the same file gives the same report. A repeated delivery of a step already done
/// does nothing.
/// </summary>
public sealed partial class ImportRunner(
    IImportJobStore store,
    ImportTargets targets,
    IWorkbookReader reader,
    IObjectStore files,
    IFileScanner scanner,
    IAccessResolver resolver,
    AuthorizationCatalog catalog,
    ICallerAccess caller,
    TimeProvider clock,
    ILogger<ImportRunner> logger) : IDomainEventSubscriber<ImportUploaded>, IDomainEventSubscriber<ImportCommitRequested>
{
    public async Task HandleAsync(ImportUploaded domainEvent, DomainEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        if (await store.FindAsync(new ImportJobId(domainEvent.JobId), cancellationToken).ConfigureAwait(false) is { Status: ImportJobStatus.Validating } job)
        {
            await RunAsync(job, job.RequestedBy, commit: false, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task HandleAsync(ImportCommitRequested domainEvent, DomainEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        if (await store.FindAsync(new ImportJobId(domainEvent.JobId), cancellationToken).ConfigureAwait(false) is { Status: ImportJobStatus.Committing } job)
        {
            await RunAsync(job, job.CommitRequestedBy, commit: true, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>What a run found and did: the rows read, the problems, the preview, and the commit when there was one.</summary>
    private sealed record Outcome(int Rows, IReadOnlyList<ImportIssue> Issues, IReadOnlyList<ImportRowPlan> Plans, ImportCommit? Commit);

    private async Task RunAsync(ImportJob job, string? subject, bool commit, CancellationToken cancellationToken)
    {
        var access = subject is null
            ? CallerAccess.Nobody
            : CallerAccess.From(catalog, await resolver.AssignmentsAsync(job.TenantId, subject, cancellationToken).ConfigureAwait(false));
        caller.Set(access, subject, signedInAt: null);

        var target = targets.Find(job.Kind);
        var outcome = await OutcomeAsync(job, target, commit, cancellationToken).ConfigureAwait(false);
        var ordered = outcome.Issues.OrderBy(i => i.Row).ThenBy(i => ColumnOrder(target, i.Column)).ToList();
        await store.ReplaceReportAsync(job, ordered, outcome.Plans, cancellationToken).ConfigureAwait(false);
        var errors = ordered.Count(i => i.Severity == ImportSeverity.Error);
        if (outcome.Commit is { Committed: true } done && errors == 0)
        {
            job.Committed(clock, done.Created, done.Updated, done.Unchanged);
        }
        else
        {
            job.Validated(clock, new ImportTotals(outcome.Rows, errors, ordered.Count(i => i.Severity == ImportSeverity.Warning)), scanner.Name);
        }

        await store.SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The file read and handed to its kind, with the caller's access of now; or the one reason it was not.</summary>
    private async Task<Outcome> OutcomeAsync(ImportJob job, IImportTarget? target, bool commit, CancellationToken cancellationToken)
    {
        if (target is null)
        {
            return Refused(ImportErrors.KindUnknown.Code);
        }

        if (!caller.Current.Has(ImportsPermissions.FilesManage) || !caller.Current.Has(target.Permission))
        {
            return Refused(ImportErrors.TargetForbidden.Code);
        }

        if (await files.GetAsync(ImportFiles.Key(job), cancellationToken).ConfigureAwait(false) is not { } file)
        {
            return Refused(ImportJobProblems.FileDeleted);
        }

        if (!await scanner.IsCleanAsync(file.Content, cancellationToken).ConfigureAwait(false))
        {
            LogInfected(logger, job.Id.ToString(), scanner.Name);
            return Refused(ImportJobProblems.FileInfected);
        }

        var read = reader.Read(file.Content, target.Columns);
        return read.IsSuccess ? await HandedAsync(target, read.Value, commit, cancellationToken).ConfigureAwait(false) : Refused(read.Error!.Code);
    }

    /// <summary>The rows validated by their kind, or committed when asked.</summary>
    private static async Task<Outcome> HandedAsync(IImportTarget target, WorkbookContent content, bool commit, CancellationToken cancellationToken)
    {
        // The commit validates again inside its transaction; a file with errors of its own is only validated.
        var committed = commit && !content.Issues.Any(i => i.Severity == ImportSeverity.Error)
            ? await target.CommitAsync(content.Rows, cancellationToken).ConfigureAwait(false)
            : null;
        var validation = committed?.Validation ?? await target.ValidateAsync(content.Rows, cancellationToken).ConfigureAwait(false);
        return new Outcome(content.Rows.Count, [.. content.Issues, .. validation.Issues], validation.Plans, committed);
    }

    private static Outcome Refused(string code) => new(0, [FileIssue(code)], [], null);

    private static ImportIssue FileIssue(string code) => new() { Row = 0, Code = code, Severity = ImportSeverity.Error };

    private static int ColumnOrder(IImportTarget? target, string? column)
    {
        var index = target is null || column is null ? -1 : target.Columns.ToList().FindIndex(c => c.Key == column);
        return index < 0 ? int.MaxValue : index;
    }

    [LoggerMessage(EventId = 7101, Level = LogLevel.Warning, Message = "Import {Job}: the file was refused by the malware scanner {Scanner}")]
    private static partial void LogInfected(ILogger logger, string job, string scanner);
}
