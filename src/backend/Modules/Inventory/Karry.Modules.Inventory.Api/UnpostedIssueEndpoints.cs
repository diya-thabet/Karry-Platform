using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Inventory.Api;

/// <summary>Issues signed on the store tablet that the stock could not post, settled by a person (ADR-0059 §5).</summary>
internal static class UnpostedIssueEndpoints
{
    private const string Unposted = "/warehouses/{warehouseId:guid}/unposted-issues";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Unposted, ListAsync)
            .RequirePermission(InventoryPermissions.StockRead)
            .RequiresFeature(Features.Inventory)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListUnpostedIssues");
        Settling(endpoints.MapPost(Unposted + "/{signedIssueId:guid}/post", PostAsync), InventoryPermissions.StockIssue, "PostSignedIssue");
        Settling(endpoints.MapPost(Unposted + "/{signedIssueId:guid}/close", CloseAsync), InventoryPermissions.StockApproveAdjustment, "CloseSignedIssue");
    }

    private static void Settling(RouteHandlerBuilder endpoint, string permission, string name) => endpoint
        .RequirePermission(permission)
        .RequiresFeature(Features.Inventory)
        .RequireIdempotencyKey()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .WithName(name);

    private static async Task<Results<Ok<UnpostedIssueListResponse>, ProblemHttpResult>> ListAsync(
        Guid warehouseId, [FromServices] IssueSettling settling, CancellationToken cancellationToken)
    {
        var result = await settling.ListAsync(new WarehouseId(warehouseId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new UnpostedIssueListResponse(UnpostedIssueResponse.Of(result.Value))) : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<UnpostedIssueResponse>, ProblemHttpResult>> PostAsync(
        [AsParameters] SignedIssueRoute route, PostUnpostedRequest request, [FromServices] IssueSettling settling, CancellationToken cancellationToken) =>
        Answer(await settling.PostAsync(route.Store, route.Issue, request, cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Ok<UnpostedIssueResponse>, ProblemHttpResult>> CloseAsync(
        [AsParameters] SignedIssueRoute route, RejectionRequest request, [FromServices] IssueSettling settling, CancellationToken cancellationToken) =>
        Answer(await settling.CloseAsync(route.Store, route.Issue, request.Reason, cancellationToken).ConfigureAwait(false));

    private static Results<Ok<UnpostedIssueResponse>, ProblemHttpResult> Answer(Result<StoreUnposted> result) =>
        result.IsSuccess ? TypedResults.Ok(UnpostedIssueResponse.Of(result.Value).Single()) : result.Error.ToProblem();
}

/// <summary>The store and the signed issue a route names.</summary>
internal sealed record SignedIssueRoute(Guid WarehouseId, Guid SignedIssueId)
{
    public WarehouseId Store => new(WarehouseId);

    public SignedIssueId Issue => new(SignedIssueId);
}

public sealed record UnpostedIssueListResponse(IReadOnlyList<UnpostedIssueResponse> Items);

/// <summary>Someone who signed; the name is empty for someone no longer among the company's people.</summary>
public sealed record IssueSignerResponse(Guid UserId, string Name);

/// <summary>A signed issue as it was signed, why the stock could not post it, and how it was settled.</summary>
public sealed record UnpostedIssueResponse
{
    public required Guid Id { get; init; }

    /// <summary><c>open</c>, <c>posted</c> or <c>closed</c>.</summary>
    public required string Status { get; init; }

    /// <summary>Why it was not posted: the code of the same refusal in the portal.</summary>
    public required string Code { get; init; }

    public Guid? WorkOrderId { get; init; }

    public Guid? AssetId { get; init; }

    public string? Reason { get; init; }

    /// <summary>As they were signed; a correction names a line by its place here, from 0.</summary>
    public required IReadOnlyList<IssueLineInput> Lines { get; init; }

    public required IReadOnlyList<string> Flags { get; init; }

    public required DateTimeOffset SignedAt { get; init; }

    public required IssueSignerResponse Issuer { get; init; }

    public required IssueSignerResponse Receiver { get; init; }

    public DateTimeOffset? SettledAt { get; init; }

    public string? SettledBy { get; init; }

    public required IReadOnlyList<IssueCorrection> Corrections { get; init; }

    public string? ClosedFor { get; init; }

    public static IReadOnlyList<UnpostedIssueResponse> Of(StoreUnposted listed)
    {
        ArgumentNullException.ThrowIfNull(listed);
        IssueSignerResponse Signer(Guid id) => new(id, listed.Names.GetValueOrDefault(id) ?? string.Empty);
        return [.. listed.Items.Select(one => new UnpostedIssueResponse
        {
            Id = one.Issue.Id.Value,
            Status = one.Unposted.Status.ToString().ToLowerInvariant(),
            Code = one.Unposted.Code,
            WorkOrderId = one.Issue.WorkOrderId,
            AssetId = one.Issue.AssetId,
            Reason = one.Issue.Reason,
            Lines = one.Issue.Lines,
            Flags = one.Issue.Flags,
            SignedAt = one.Issue.SignedAt,
            Issuer = Signer(one.Issue.IssuerId),
            Receiver = Signer(one.Issue.ReceiverId),
            SettledAt = one.Unposted.SettledAt,
            SettledBy = one.Unposted.SettledBy,
            Corrections = one.Unposted.Corrections,
            ClosedFor = one.Unposted.ClosedFor,
        })];
    }
}
