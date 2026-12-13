using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Integrity.Application;
using Karry.Modules.Integrity.Domain;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Integrity.Api;

/// <summary>A case in a list.</summary>
public sealed record CaseResponse
{
    public required Guid Id { get; init; }

    public Guid? SiteId { get; init; }

    public required string Title { get; init; }

    public string? Assignee { get; init; }

    public required DateTimeOffset OpenedAt { get; init; }

    public string? OpenedBy { get; init; }

    public DateTimeOffset? ResolvedAt { get; init; }

    public string? ResolvedBy { get; init; }

    public string? Resolution { get; init; }

    public string? ResolutionComment { get; init; }

    public required string Version { get; init; }

    public static CaseResponse From(IntegrityCase found)
    {
        ArgumentNullException.ThrowIfNull(found);
        return new CaseResponse
        {
            Id = found.Id.Value,
            SiteId = found.SiteId,
            Title = found.Title,
            Assignee = found.Assignee,
            OpenedAt = found.OpenedAt,
            OpenedBy = found.OpenedBy,
            ResolvedAt = found.ResolvedAt,
            ResolvedBy = found.ResolvedBy,
            Resolution = found.Resolution,
            ResolutionComment = found.ResolutionComment,
            Version = RecordVersionHttp.ETag(found.Version),
        };
    }
}

public sealed record CaseCommentResponse(Guid Id, DateTimeOffset At, string? By, string Text);

/// <summary>A case with its flags and comments.</summary>
public sealed record CaseFileResponse(CaseResponse Case, IReadOnlyList<IntegrityFlagResponse> Flags, IReadOnlyList<CaseCommentResponse> Comments)
{
    public static CaseFileResponse From(CaseFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return new CaseFileResponse(
            CaseResponse.From(file.Case),
            [.. file.Flags.Select(IntegrityFlagResponse.From)],
            [.. file.Comments.Select(c => new CaseCommentResponse(c.Id, c.At, c.By, c.Text))]);
    }
}

public sealed record CaseListResponse(IReadOnlyList<CaseResponse> Items);

public sealed record CaseAssigneesResponse(IReadOnlyList<CaseCandidate> Items);

/// <summary>What a change to an existing case comes with.</summary>
public sealed class CaseChange
{
    [FromRoute(Name = "caseId")]
    public Guid CaseId { get; set; }

    /// <summary>The case's <c>version</c> the form was filled from: a newer one is a 409 (H-C1).</summary>
    [FromHeader(Name = "If-Match")]
    public string? IfMatch { get; set; }
}

/// <summary>Cases under <c>/api/v1/integrity/cases</c> (ADR-0048).</summary>
internal static class CaseEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/cases", ListAsync).RequirePermission(IntegrityPermissions.FlagsRead)
            .ProducesProblem(StatusCodes.Status400BadRequest).WithName("ListIntegrityCases");
        endpoints.MapGet("/cases/{caseId:guid}", ReadAsync).RequirePermission(IntegrityPermissions.FlagsRead)
            .ProducesProblem(StatusCodes.Status404NotFound).WithName("ReadIntegrityCase");
        endpoints.MapGet("/cases/{caseId:guid}/assignees", AssigneesAsync).RequirePermission(IntegrityPermissions.CasesManage)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound).WithName("ListIntegrityCaseAssignees");
        Refusals(endpoints.MapPost("/cases", OpenAsync).RequirePermission(IntegrityPermissions.CasesManage)).WithName("OpenIntegrityCase");
        Refusals(endpoints.MapPut("/cases/{caseId:guid}/assignee", AssignAsync).RequirePermission(IntegrityPermissions.CasesManage))
            .WithName("AssignIntegrityCase");
        Refusals(endpoints.MapPost("/cases/{caseId:guid}/comments", CommentAsync).RequirePermission(IntegrityPermissions.CasesManage))
            .WithName("CommentOnIntegrityCase");
        Refusals(endpoints.MapPost("/cases/{caseId:guid}/resolve", ResolveAsync).RequirePermission(IntegrityPermissions.FlagsSettle))
            .ProducesProblem(StatusCodes.Status401Unauthorized).WithName("ResolveIntegrityCase");
    }

    private static RouteHandlerBuilder Refusals(RouteHandlerBuilder route) => route
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

    private static async Task<Results<Ok<CaseListResponse>, ProblemHttpResult>> ListAsync(
        [FromQuery] string? status, [FromServices] CaseOperations cases, CancellationToken cancellationToken)
    {
        var found = await cases.ListAsync(status, cancellationToken).ConfigureAwait(false);
        return found.IsSuccess ? TypedResults.Ok(new CaseListResponse([.. found.Value.Select(CaseResponse.From)])) : found.Error.ToProblem();
    }

    private static async Task<Results<Ok<CaseFileResponse>, ProblemHttpResult>> ReadAsync(
        Guid caseId, [FromServices] CaseOperations cases, CancellationToken cancellationToken) =>
        Answer(await cases.ReadAsync(new IntegrityCaseId(caseId), cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Ok<CaseAssigneesResponse>, ProblemHttpResult>> AssigneesAsync(
        Guid caseId, [FromServices] CaseCandidates candidates, CancellationToken cancellationToken)
    {
        var offered = await candidates.OfAsync(new IntegrityCaseId(caseId), cancellationToken).ConfigureAwait(false);
        return offered.IsSuccess ? TypedResults.Ok(new CaseAssigneesResponse(offered.Value)) : offered.Error.ToProblem();
    }

    private static async Task<Results<Ok<CaseFileResponse>, ProblemHttpResult>> OpenAsync(
        NewCaseInput request, [FromServices] CaseOperations cases, CancellationToken cancellationToken) =>
        Answer(await cases.OpenAsync(request, cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Ok<CaseFileResponse>, ProblemHttpResult>> AssignAsync(
        [AsParameters] CaseChange change, AssignInput request, [FromServices] CaseOperations cases, CancellationToken cancellationToken)
    {
        var expected = RecordVersionHttp.Expected(change.IfMatch);
        return expected.IsSuccess
            ? Answer(await cases.AssignAsync(new CaseEdit(new IntegrityCaseId(change.CaseId), expected.Value), request, cancellationToken).ConfigureAwait(false))
            : expected.Error.ToProblem();
    }

    private static async Task<Results<Ok<CaseFileResponse>, ProblemHttpResult>> CommentAsync(
        Guid caseId, CommentInput request, [FromServices] CaseOperations cases, CancellationToken cancellationToken) =>
        Answer(await cases.CommentAsync(new IntegrityCaseId(caseId), request, cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Ok<CaseFileResponse>, ProblemHttpResult>> ResolveAsync(
        [AsParameters] CaseChange change, ResolveInput request, [FromServices] CaseOperations cases, CancellationToken cancellationToken)
    {
        var expected = RecordVersionHttp.Expected(change.IfMatch);
        return expected.IsSuccess
            ? Answer(await cases.ResolveAsync(new CaseEdit(new IntegrityCaseId(change.CaseId), expected.Value), request, cancellationToken).ConfigureAwait(false))
            : expected.Error.ToProblem();
    }

    private static Results<Ok<CaseFileResponse>, ProblemHttpResult> Answer(Result<CaseFile> file) =>
        file.IsSuccess ? TypedResults.Ok(CaseFileResponse.From(file.Value)) : file.Error.ToProblem();
}
