using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Modules;
using Karry.Modules.Imports.Application;
using Karry.Modules.Imports.Domain;
using Karry.Modules.Imports.Infrastructure;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Imports.Api;

/// <summary>
/// Loading a company's data from Excel (US-P1-ORG-03, ADR-0027): templates per kind, then upload, validation report,
/// preview and commit. Routes under <c>/api/v1/imports</c>.
/// </summary>
public sealed class ImportsModule : IModule
{
    public const string WorkbookContentType = ImportFiles.ContentType;

    public string Name => "imports";

    public IReadOnlyList<PermissionDefinition> Permissions => ImportsPermissions.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var connectionString = configuration.GetConnectionString("Karry");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            // Host without a database (some host tests): templates still work, jobs fail only when called.
            services.AddImportsInfrastructure();
            return;
        }

        services.AddImportsInfrastructure(connectionString, configuration);
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/templates/{kind}", TemplateAsync)
            .RequirePermission(ImportsPermissions.FilesManage)
            .Produces(StatusCodes.Status200OK, contentType: WorkbookContentType)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("DownloadImportTemplate");

        endpoints.MapPost("", UploadAsync)
            .RequirePermission(ImportsPermissions.FilesManage)
            .RequireIdempotencyKey()
            .Accepts<IFormFile>(WorkbookContentType)
            .WithMaxBody(2L * ImportErrors.MaxBytes)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("UploadImport");

        endpoints.MapGet("", ListAsync)
            .RequirePermission(ImportsPermissions.FilesManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("ListImports");

        endpoints.MapGet("/{importId:guid}", GetAsync)
            .RequirePermission(ImportsPermissions.FilesManage)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetImport");

        endpoints.MapGet("/{importId:guid}/issues", IssuesAsync)
            .RequirePermission(ImportsPermissions.FilesManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListImportIssues");

        endpoints.MapGet("/{importId:guid}/rows", RowsAsync)
            .RequirePermission(ImportsPermissions.FilesManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListImportRows");

        endpoints.MapPost("/{importId:guid}/commit", CommitAsync)
            .RequirePermission(ImportsPermissions.FilesManage)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("CommitImport");

        endpoints.MapPost("/{importId:guid}/discard", DiscardAsync)
            .RequirePermission(ImportsPermissions.FilesManage)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("DiscardImport");
    }

    /// <summary>The template of a kind (<c>sites</c>, <c>assets</c>, <c>meters</c>, <c>materials</c>, <c>users</c>) in French or English.</summary>
    private static async Task<IResult> TemplateAsync(string kind, string? language, [FromServices] ImportTemplates templates, CancellationToken cancellationToken)
    {
        var template = await templates.TemplateAsync(kind, language, cancellationToken).ConfigureAwait(false);
        return template.IsSuccess
            ? Results.File(template.Value, WorkbookContentType, $"karry-{kind}-{language ?? "fr"}.xlsx")
            : template.Error.ToProblem();
    }

    /// <summary>
    /// Uploads a filled-in template (the body is the <c>.xlsx</c>) for a kind; the file is checked,
    /// kept, and validated by the worker. 202 with the job, in state <c>validating</c>.
    /// </summary>
    private static async Task<Results<Accepted<ImportResponse>, ProblemHttpResult>> UploadAsync(
        [AsParameters] ImportUploadCall call)
    {
        // One byte more than allowed is enough to refuse; a larger body is never read into memory.
        var buffer = new byte[ImportErrors.MaxBytes + 1];
        var length = 0;
        int read;
        while (length < buffer.Length && (read = await call.Request.Body.ReadAsync(buffer.AsMemory(length), call.CancellationToken).ConfigureAwait(false)) > 0)
        {
            length += read;
        }

        var job = await call.Imports.UploadAsync(call.Kind, call.FileName, buffer[..length], call.CancellationToken).ConfigureAwait(false);
        return job.IsSuccess
            ? TypedResults.Accepted($"/api/v1/imports/{job.Value.Id}", ImportResponses.Of(job.Value))
            : job.Error!.ToProblem();
    }

    /// <summary>The company's imports, newest first; cursor paging (<c>nextCursor</c> is null on the last page).</summary>
    private static async Task<Results<Ok<ImportListResponse>, ProblemHttpResult>> ListAsync(
        [FromServices] ImportJobOperations imports, CancellationToken cancellationToken, string? cursor = null, int? limit = null)
    {
        var page = await imports.ListAsync(cursor, limit, cancellationToken).ConfigureAwait(false);
        return page.IsSuccess
            ? TypedResults.Ok(new ImportListResponse([.. page.Value.Items.Select(ImportResponses.Of)], page.Value.NextCursor))
            : page.Error!.ToProblem();
    }

    /// <summary>State and counts of an import; poll it while it is <c>validating</c> or <c>committing</c>.</summary>
    private static async Task<Results<Ok<ImportResponse>, ProblemHttpResult>> GetAsync(
        Guid importId, [FromServices] ImportJobOperations imports, CancellationToken cancellationToken) =>
        Respond(await imports.GetAsync(new ImportJobId(importId), cancellationToken).ConfigureAwait(false));

    /// <summary>The problems of the last validation in file order, with their cells; <c>severity</c> keeps errors or warnings only.</summary>
    private static async Task<Results<Ok<ImportIssueListResponse>, ProblemHttpResult>> IssuesAsync(
        [AsParameters] ImportIssuesCall call)
    {
        var page = await call.Imports.IssuesAsync(new ImportJobId(call.ImportId), new IssueSearch(call.Severity, call.Cursor, call.Limit), call.CancellationToken).ConfigureAwait(false);
        return page.IsSuccess
            ? TypedResults.Ok(new ImportIssueListResponse([.. page.Value.Items.Select(ImportResponses.Of)], page.Value.NextCursor))
            : page.Error!.ToProblem();
    }

    /// <summary>The preview: for each row without an error, its key and what a commit would do.</summary>
    private static async Task<Results<Ok<ImportRowListResponse>, ProblemHttpResult>> RowsAsync(
        [AsParameters] ImportRowsCall call)
    {
        var page = await call.Imports.RowsAsync(new ImportJobId(call.ImportId), call.Cursor, call.Limit, call.CancellationToken).ConfigureAwait(false);
        return page.IsSuccess
            ? TypedResults.Ok(new ImportRowListResponse([.. page.Value.Items.Select(r => new ImportRowResponse(r.Row, r.Key, r.Action))], page.Value.NextCursor))
            : page.Error!.ToProblem();
    }

    /// <summary>Asks the worker to commit a validated import without errors; the job turns <c>committing</c>.</summary>
    private static async Task<Results<Ok<ImportResponse>, ProblemHttpResult>> CommitAsync(
        Guid importId, [FromServices] ImportJobOperations imports, CancellationToken cancellationToken) =>
        Respond(await imports.CommitAsync(new ImportJobId(importId), cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Ok<ImportResponse>, ProblemHttpResult>> DiscardAsync(
        Guid importId, [FromServices] ImportJobOperations imports, CancellationToken cancellationToken) =>
        Respond(await imports.DiscardAsync(new ImportJobId(importId), cancellationToken).ConfigureAwait(false));

    private static Results<Ok<ImportResponse>, ProblemHttpResult> Respond(Result<ImportJob> result) =>
        result.IsSuccess ? TypedResults.Ok(ImportResponses.Of(result.Value)) : result.Error!.ToProblem();
}
