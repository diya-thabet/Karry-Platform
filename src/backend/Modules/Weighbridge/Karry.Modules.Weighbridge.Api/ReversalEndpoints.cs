using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Weighbridge.Api;

/// <summary>
/// Ticket reversals (US-P3-WB-02, ADR-0051): asked for at the desk (sync), read on the caller's sites, countersigned or
/// declined by a controller after a recent sign-in.
/// </summary>
internal static class ReversalEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/reversals", ListAsync)
            .RequirePermission(WeighbridgePermissions.TicketsRead)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithName("ListTicketReversals");

        endpoints.MapGet("/reversals/{reversalId:guid}", GetAsync)
            .RequirePermission(WeighbridgePermissions.TicketsRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetTicketReversal");

        // The decision has the weight of the sale it cancels: a recent sign-in (step-up), on the version read.
        Decision(endpoints.MapPost("/reversals/{reversalId:guid}/countersign", CountersignAsync)).WithName("CountersignTicketReversal");
        Decision(endpoints.MapPost("/reversals/{reversalId:guid}/decline", DeclineAsync)).WithName("DeclineTicketReversal");
    }

    /// <summary>A controller's decision: the permission, a recent sign-in, and the problems it may answer.</summary>
    private static RouteHandlerBuilder Decision(RouteHandlerBuilder route) => route
        .RequirePermission(WeighbridgePermissions.ReversalsCountersign)
        .RequireRecentSignIn()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

    /// <summary><c>siteId</c>, <c>ticketId</c>: one of each; <c>status</c>: pending, effective or declined. The newest 200.</summary>
    private static async Task<Results<Ok<ReversalListResponse>, ProblemHttpResult>> ListAsync(
        [FromServices] ReversalReading reversals, [AsParameters] ReversalListQuery query, CancellationToken cancellationToken)
    {
        var status = ReversalResponse.StatusOf(query.Status);
        if (!status.IsSuccess)
        {
            return status.Error.ToProblem();
        }

        var found = await reversals.ListAsync(query.ToQuery(status.Value), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new ReversalListResponse([.. found.Select(ReversalResponse.From)]));
    }

    private static async Task<Results<Ok<ReversalResponse>, ProblemHttpResult>> GetAsync(
        Guid reversalId, [FromServices] ReversalReading reversals, HttpResponse response, CancellationToken cancellationToken)
    {
        var result = await reversals.GetAsync(new TicketReversalId(reversalId), cancellationToken).ConfigureAwait(false);
        return Answer(result, response);
    }

    /// <summary><c>If-Match</c>: the <c>ETag</c> (or <c>version</c>) read; a reversal decided since is a 409.</summary>
    private static Task<Results<Ok<ReversalResponse>, ProblemHttpResult>> CountersignAsync(
        Guid reversalId, [FromHeader(Name = "If-Match")] string? ifMatch, [AsParameters] ReversalCall call) =>
        DecidedAsync(ifMatch, call, expected => call.Decisions.CountersignAsync(reversalId, expected, call.CancellationToken));

    /// <summary><c>reason</c>: why the controller refuses (1 to 500 characters); <c>If-Match</c> as to countersign.</summary>
    private static Task<Results<Ok<ReversalResponse>, ProblemHttpResult>> DeclineAsync(
        Guid reversalId, ReversalDeclineInput request, [FromHeader(Name = "If-Match")] string? ifMatch, [AsParameters] ReversalCall call) =>
        DecidedAsync(ifMatch, call, expected => call.Decisions.DeclineAsync(reversalId, request, expected, call.CancellationToken));

    /// <summary>The decision on the version <paramref name="ifMatch"/> names, answered with the reversal and its new <c>ETag</c>.</summary>
    private static async Task<Results<Ok<ReversalResponse>, ProblemHttpResult>> DecidedAsync(
        string? ifMatch, ReversalCall call, Func<uint?, Task<Result<TicketReversal>>> decide)
    {
        var expected = RecordVersionHttp.Expected(ifMatch);
        if (!expected.IsSuccess)
        {
            return expected.Error.ToProblem();
        }

        return Answer(await decide(expected.Value).ConfigureAwait(false), call.Response);
    }

    private static Results<Ok<ReversalResponse>, ProblemHttpResult> Answer(Result<TicketReversal> result, HttpResponse response)
    {
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        response.SetETag(result.Value.Version);
        return TypedResults.Ok(ReversalResponse.From(result.Value));
    }
}

/// <summary>What the host gives a decision: the decisions service, the response (its <c>ETag</c>), the cancellation.</summary>
internal readonly record struct ReversalCall([property: FromServices] ReversalDecisions Decisions, HttpResponse Response, CancellationToken CancellationToken);

/// <summary>The reversal list's filters, from the query string.</summary>
internal sealed record ReversalListQuery
{
    [FromQuery(Name = "siteId")]
    public Guid? SiteId { get; init; }

    [FromQuery(Name = "ticketId")]
    public Guid? TicketId { get; init; }

    [FromQuery(Name = "status")]
    public string? Status { get; init; }

    public ReversalQuery ToQuery(ReversalStatus? status) => new()
    {
        SiteId = SiteId,
        TicketId = TicketId,
        Status = status,
        Take = TicketReading.MaxTake,
    };
}

public sealed record ReversalListResponse(IReadOnlyList<ReversalResponse> Items);

/// <summary>
/// A ticket's reversal (ADR-0051): the original, why, the weighmaster who signed it and when; <c>Status</c> (pending,
/// effective, declined) and the decision; <c>Version</c> to send back as <c>If-Match</c>.
/// </summary>
public sealed record ReversalResponse
{
    public static readonly Error StatusInvalid = Error.Validation("weighbridge.reversal_status_invalid", "The status is pending, effective or declined.");

    public required Guid Id { get; init; }

    public required Guid TicketId { get; init; }

    public required Guid SiteId { get; init; }

    public required string Reason { get; init; }

    public required Guid Weighmaster { get; init; }

    public required DateTimeOffset RequestedAt { get; init; }

    public required string Status { get; init; }

    public string? DecidedBy { get; init; }

    public DateTimeOffset? DecidedAt { get; init; }

    public string? DeclineReason { get; init; }

    public required string Version { get; init; }

    /// <summary>A status as the API writes it, or null for none; an unknown one is refused.</summary>
    public static Result<ReversalStatus?> StatusOf(string? code) => code switch
    {
        null => (ReversalStatus?)null,
        "pending" => ReversalStatus.Pending,
        "effective" => ReversalStatus.Effective,
        "declined" => ReversalStatus.Declined,
        _ => StatusInvalid,
    };

    public static ReversalResponse From(TicketReversal reversal)
    {
        ArgumentNullException.ThrowIfNull(reversal);
        return new ReversalResponse
        {
            Id = reversal.Id.Value,
            TicketId = reversal.TicketId.Value,
            SiteId = reversal.SiteId,
            Reason = reversal.Reason,
            Weighmaster = reversal.Weighmaster,
            RequestedAt = reversal.RequestedAt,
            Status = reversal.Status.ToString().ToLowerInvariant(),
            DecidedBy = reversal.DecidedBy,
            DecidedAt = reversal.DecidedAt,
            DeclineReason = reversal.DeclineReason,
            Version = RecordVersionHttp.ETag(reversal.Version),
        };
    }
}
