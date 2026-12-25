using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Modules;
using Karry.Modules.Verification.Application;
using Karry.Modules.Verification.Domain;
using Karry.Modules.Verification.Infrastructure;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Verification.Api;

/// <summary>
/// Verification (ADR-0037): a review item for every record version the other modules submit, decided by a controller.
/// Routes under <c>/api/v1/verification</c>.
/// </summary>
public sealed class VerificationModule : IModule
{
    public string Name => "verification";

    public IReadOnlyList<PermissionDefinition> Permissions => VerificationPermissions.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var connectionString = configuration.GetConnectionString("Karry");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            // Host without a database (some host tests): endpoints still map ([FromServices]) and fail only when called.
            return;
        }

        services.AddVerificationInfrastructure(connectionString);
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/items", SearchItemsAsync)
            .RequirePermission(VerificationPermissions.ItemsRead)
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("SearchReviewItems");

        endpoints.MapGet("/policies", ListPoliciesAsync)
            .RequirePermission(VerificationPermissions.ItemsRead)
            .WithName("ListReviewPolicies");

        endpoints.MapPut("/policies/{recordType}", PublishPolicyAsync)
            .RequirePermission(ReviewPolicyPermissions.Manage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("PublishReviewPolicy");

        endpoints.MapPost("/items/approve", ApproveManyAsync)
            .RequirePermission(VerificationPermissions.ItemsReview)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ApproveReviewItems");

        endpoints.MapPost("/items/{itemId:guid}/approve", ApproveAsync)
            .RequirePermission(VerificationPermissions.ItemsReview)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ApproveReviewItem");

        endpoints.MapPost("/items/{itemId:guid}/correct", CorrectAsync)
            .RequirePermission(VerificationPermissions.ItemsReview)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("CorrectReviewItem");

        endpoints.MapPost("/items/{itemId:guid}/second-approve", SecondApproveAsync)
            .RequirePermission(VerificationPermissions.ItemsSecondApprove)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("SecondApproveReviewItem");

        endpoints.MapPost("/items/{itemId:guid}/reject", RejectAsync)
            .RequirePermission(VerificationPermissions.ItemsReview)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("RejectReviewItem");
    }

    /// <summary>
    /// Approves an entry (US-P2-VER-02). <c>If-Match</c>: the item's <c>version</c> the reviewer saw; a newer one is a
    /// 409 (TC-P2-VER-008). One's own entry, or a machine one operated in its time, is a 403 (ADR-0037 §4).
    /// </summary>
    private static Task<Results<Ok<ReviewItemResponse>, ProblemHttpResult>> ApproveAsync([AsParameters] ReviewItemCall call) =>
        DecideAsync(call, seen => call.Decisions.ApproveAsync(seen, call.CancellationToken));

    /// <summary>Rejects an entry with a reason code and a comment of 10 to 500 characters (US-P2-VER-03); same rules as approving.</summary>
    private static Task<Results<Ok<ReviewItemResponse>, ProblemHttpResult>> RejectAsync([AsParameters] ReviewItemCall call, RejectEntry request) =>
        DecideAsync(call, seen => call.Decisions.RejectAsync(seen, request, call.CancellationToken));

    /// <summary>
    /// Approves 1 to 100 entries in one decision (US-P2-VER-02 AC1, AC2): each with the <c>version</c> the reviewer saw;
    /// all of them or none (a flagged entry, one decided or changed meanwhile, one outside the caller's sites or refused
    /// by separation of duties stops the whole batch). One ledger entry lists every item and its record hash.
    /// </summary>
    private static async Task<Results<Ok<BulkApprovalResponse>, ProblemHttpResult>> ApproveManyAsync(
        ApproveItems request, [FromServices] ReviewDecisions decisions, CancellationToken cancellationToken)
    {
        var items = new List<SeenItem>();
        foreach (var item in request.Items ?? [])
        {
            var expected = RecordVersionHttp.Expected(item.Version);
            if (!expected.IsSuccess)
            {
                return expected.Error.ToProblem();
            }

            items.Add(new SeenItem(item.Id, expected.Value));
        }

        var result = await decisions.ApproveManyAsync(items, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Ok(new BulkApprovalResponse(result.Value.Batch.Id.Value, [.. result.Value.Items.Select(ReviewItemResponse.From)]))
            : result.Error.ToProblem();
    }

    /// <summary>
    /// Corrects an entry (US-P2-VER-04): <c>fields</c> by name with their new values, and a reason of 10 to 500
    /// characters; <c>If-Match</c> as for approving; a recent sign-in. Returns the corrected item and the new version's
    /// item, approved or awaiting a second approver.
    /// </summary>
    private static async Task<Results<Ok<CorrectionResponse>, ProblemHttpResult>> CorrectAsync([AsParameters] ReviewItemCall call, CorrectEntry request)
    {
        var seen = call.Seen();
        if (!seen.IsSuccess)
        {
            return seen.Error.ToProblem();
        }

        var result = await call.Decisions.CorrectAsync(seen.Value, request, call.CancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Ok(new CorrectionResponse(ReviewItemResponse.From(result.Value.Corrected), ReviewItemResponse.From(result.Value.Next)))
            : result.Error.ToProblem();
    }

    /// <summary>Approves a correction beyond the thresholds (US-P2-VER-04 AC3): another person than the corrector.</summary>
    private static Task<Results<Ok<ReviewItemResponse>, ProblemHttpResult>> SecondApproveAsync([AsParameters] ReviewItemCall call) =>
        DecideAsync(call, seen => call.Decisions.SecondApproveAsync(seen, call.CancellationToken));

    /// <summary>
    /// The review policy of every record type as the company runs it (US-P2-VER-05): the version in force (0 and the
    /// defaults when none was published) and every version published, oldest first.
    /// </summary>
    private static async Task<Ok<ReviewPolicyListResponse>> ListPoliciesAsync([FromServices] ReviewPolicies policies, CancellationToken cancellationToken)
    {
        var published = await policies.ListAsync(cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        return TypedResults.Ok(new ReviewPolicyListResponse([.. ReviewPolicies.RecordTypes.Select(type =>
        {
            var versions = published.Where(p => p.RecordType == type).ToList();
            var current = versions.Where(p => p.EffectiveFrom <= now).MaxBy(p => p.Version);
            return new ReviewPolicyResponse(type, current is null ? ReviewPolicyVersionResponse.Defaults : ReviewPolicyVersionResponse.From(current),
                [.. versions.Select(ReviewPolicyVersionResponse.From)]);
        })]));
    }

    /// <summary>
    /// Publishes a new version of a record type's policy (US-P2-VER-05 AC2): effective now or from a later date, never
    /// before; ledgered; items already created keep the version they started under (TC-P2-VER-007).
    /// </summary>
    private static async Task<Results<Ok<ReviewPolicyVersionResponse>, ProblemHttpResult>> PublishPolicyAsync(
        string recordType, PublishPolicy request, [FromServices] ReviewPolicies policies, CancellationToken cancellationToken)
    {
        var result = await policies.PublishAsync(recordType, request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(ReviewPolicyVersionResponse.From(result.Value)) : result.Error.ToProblem();
    }

    /// <summary>One decision on the version the reviewer saw, and the item as it is after it (its <c>ETag</c>).</summary>
    private static async Task<Results<Ok<ReviewItemResponse>, ProblemHttpResult>> DecideAsync(ReviewItemCall call, Func<SeenItem, Task<Result<ReviewItem>>> decide)
    {
        var seen = call.Seen();
        if (!seen.IsSuccess)
        {
            return seen.Error.ToProblem();
        }

        var result = await decide(seen.Value).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        call.Response.SetETag(result.Value.Version);
        return TypedResults.Ok(ReviewItemResponse.From(result.Value));
    }

    /// <summary>
    /// The review queue of the caller's sites (US-P2-VER-01): <c>status</c> pending (default), reviewed or all; by site,
    /// record type, asset, producer (<c>producedBy</c>), flag code and covered time (<c>coveredFrom</c> inclusive,
    /// <c>coveredBefore</c> exclusive); <c>overdue</c> only the items escalated for waiting past their due time;
    /// <c>sort</c> <c>created</c> (default, oldest first) or <c>risk</c> (overdue, then flagged, then oldest; ADR-0038 §1);
    /// <c>cursor</c> is the last item ID of the previous page. The page carries an <c>ETag</c>: with
    /// <c>If-None-Match</c> an unchanged page is a 304 without a body (the console polls, ADR-0038 §3).
    /// </summary>
    private static async Task<Results<Ok<ReviewItemListResponse>, StatusCodeHttpResult, ProblemHttpResult>> SearchItemsAsync([AsParameters] ReviewQueueCall call)
    {
        var result = await call.Items.SearchAsync(call.Search(), call.CancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        var tag = PageTag(result.Value);
        call.Response.Headers.ETag = tag;
        call.Response.Headers.CacheControl = "private, no-cache";
        return string.Equals(call.IfNoneMatch, tag, StringComparison.Ordinal)
            ? TypedResults.StatusCode(StatusCodes.Status304NotModified)
            : TypedResults.Ok(new ReviewItemListResponse([.. result.Value.Items.Select(ReviewItemResponse.From)], result.Value.NextCursor));
    }

    /// <summary>The page as it is now: each item and its row version, and where the next page starts.</summary>
    private static string PageTag(ReviewPage page)
    {
        var text = string.Join(';', page.Items.Select(i => $"{i.Id.Value:N}.{i.Version}")) + "|" + page.NextCursor?.ToString("N");
        return $"\"{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..32]}\"";
    }
}
