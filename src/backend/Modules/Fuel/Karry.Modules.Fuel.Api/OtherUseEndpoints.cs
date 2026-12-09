using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Fuel.Application;
using Karry.Modules.Fuel.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Fuel.Api;

/// <summary>Fuel given to something that is not a machine (US-P3-FUEL-05): signed on tablets, decided on in the portal after a fresh sign-in.</summary>
internal static class OtherUseEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/storages/{storageId:guid}/other-uses", ListAsync)
            .RequirePermission(FuelPermissions.StoragesRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListFuelOtherUses");

        endpoints.MapPost("/other-uses/{otherUseId:guid}/decision", DecideAsync)
            .RequirePermission(FuelPermissions.OtherUseApprove)
            .RequireRecentSignIn()
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("DecideFuelOtherUse");
    }

    private static async Task<Results<Ok<OtherUseListResponse>, ProblemHttpResult>> ListAsync(Guid storageId, [AsParameters] OtherUseCall call)
    {
        var uses = await call.OtherUses.ListAsync(new StorageId(storageId), call.Context.RequestAborted).ConfigureAwait(false);
        return uses.IsSuccess ? TypedResults.Ok(new OtherUseListResponse([.. uses.Value.Select(OtherUseResponse.From)])) : uses.Error.ToProblem();
    }

    private static async Task<Results<Ok<OtherUseResponse>, ProblemHttpResult>> DecideAsync(Guid otherUseId, DecisionInput request, [AsParameters] OtherUseCall call)
    {
        var decided = await call.OtherUses.DecideAsync(new OtherUseId(otherUseId), request, call.Context.RequestAborted).ConfigureAwait(false);
        return decided.IsSuccess ? TypedResults.Ok(OtherUseResponse.From(decided.Value)) : decided.Error.ToProblem();
    }
}

/// <summary>A call about other uses.</summary>
internal sealed class OtherUseCall
{
    [FromServices]
    public OtherUseOperations OtherUses { get; set; } = null!;

    public HttpContext Context { get; set; } = null!;
}

/// <summary>Newest first.</summary>
public sealed record OtherUseListResponse(IReadOnlyList<OtherUseResponse> Items);

/// <summary>The decision on an other use: <c>approved</c> or <c>declined</c>, who decided, when, and the note.</summary>
public sealed record OtherUseDecisionResponse(string Verdict, string? Note, string? DecidedBy, DateTimeOffset DecidedAt);

/// <summary>An other use with the reason it was signed with; <c>Decision</c> is null while it is pending.</summary>
public sealed record OtherUseResponse
{
    public required Guid Id { get; init; }

    public required DateTimeOffset At { get; init; }

    public required string Kind { get; init; }

    public required string Counterparty { get; init; }

    public required decimal Litres { get; init; }

    public required string Reason { get; init; }

    public required IReadOnlyList<string> Flags { get; init; }

    public required Guid SignerId { get; init; }

    public OtherUseDecisionResponse? Decision { get; init; }

    public static OtherUseResponse From(OtherUseView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var (use, decision) = (view.Use, view.Decision);
        return new()
        {
            Id = use.Id.Value,
            At = use.At,
            Kind = OtherUseRules.KindCode(use.Kind)!,
            Counterparty = use.Counterparty,
            Litres = use.Litres,
            Reason = use.Reason,
            Flags = use.Flags,
            SignerId = use.SignerId,
            Decision = decision is null ? null : new OtherUseDecisionResponse(decision.Verdict == OtherUseVerdict.Approved ? "approved" : "declined", decision.Note, decision.DecidedBy, decision.DecidedAt),
        };
    }
}
