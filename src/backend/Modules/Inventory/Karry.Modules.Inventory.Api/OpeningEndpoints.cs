using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Entitlements;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Inventory.Api;

/// <summary>What a store held at the start: submitted by one person, approved by another (US-P5-INV-03).</summary>
internal static class OpeningEndpoints
{
    private const string Openings = "/warehouses/{warehouseId:guid}/openings";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        Reading(endpoints.MapGet(Openings, ListAsync), "ListOpeningBalances");
        Reading(endpoints.MapGet(Openings + "/{openingId:guid}", GetAsync), "GetOpeningBalance");
        Writing(endpoints.MapPost(Openings, SubmitAsync), InventoryPermissions.StockReceive, "SubmitOpeningBalance");
        Writing(endpoints.MapPost(Openings + "/{openingId:guid}/approve", ApproveAsync), InventoryPermissions.StockApproveOpening, "ApproveOpeningBalance");
        Writing(endpoints.MapPost(Openings + "/{openingId:guid}/reject", RejectAsync), InventoryPermissions.StockApproveOpening, "RejectOpeningBalance");
    }

    private static RouteHandlerBuilder Reading(RouteHandlerBuilder endpoint, string name) => endpoint
        .RequirePermission(InventoryPermissions.StockRead)
        .RequiresFeature(Features.Inventory)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithName(name);

    private static RouteHandlerBuilder Writing(RouteHandlerBuilder endpoint, string permission, string name) => endpoint
        .RequirePermission(permission)
        .RequiresFeature(Features.Inventory)
        .RequireIdempotencyKey()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .WithName(name);

    private static async Task<Results<Ok<OpeningListResponse>, ProblemHttpResult>> ListAsync(
        Guid warehouseId, [FromServices] OpeningBalances openings, CancellationToken cancellationToken)
    {
        var result = await openings.ListAsync(new WarehouseId(warehouseId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new OpeningListResponse([.. result.Value.Select(OpeningResponse.Of)])) : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<OpeningResponse>, ProblemHttpResult>> GetAsync(
        [AsParameters] OpeningRoute route, [FromServices] OpeningBalances openings, CancellationToken cancellationToken) =>
        Answer(await openings.GetAsync(route.Store, route.Opening, cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Created<OpeningResponse>, ProblemHttpResult>> SubmitAsync(
        Guid warehouseId, OpeningRequest request, [FromServices] OpeningBalances openings, CancellationToken cancellationToken)
    {
        var result = await openings.SubmitAsync(new WarehouseId(warehouseId), request.Lines, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/inventory/warehouses/{warehouseId}/openings/{result.Value.Opening.Id}", OpeningResponse.Of(result.Value))
            : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<OpeningResponse>, ProblemHttpResult>> ApproveAsync(
        [AsParameters] OpeningRoute route, [FromServices] OpeningBalances openings, CancellationToken cancellationToken) =>
        Answer(await openings.ApproveAsync(route.Store, route.Opening, cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Ok<OpeningResponse>, ProblemHttpResult>> RejectAsync(
        [AsParameters] OpeningRoute route, RejectionRequest request, [FromServices] OpeningBalances openings, CancellationToken cancellationToken) =>
        Answer(await openings.RejectAsync(route.Store, route.Opening, request.Reason, cancellationToken).ConfigureAwait(false));

    private static Results<Ok<OpeningResponse>, ProblemHttpResult> Answer(Karry.SharedKernel.Results.Result<StoreOpening> result) =>
        result.IsSuccess ? TypedResults.Ok(OpeningResponse.Of(result.Value)) : result.Error.ToProblem();
}

/// <summary>The store and the opening balance a route names.</summary>
internal sealed record OpeningRoute(Guid WarehouseId, Guid OpeningId)
{
    public WarehouseId Store => new(WarehouseId);

    public OpeningBalanceId Opening => new(OpeningId);
}

/// <summary>What was in the store, line by line, as for goods received.</summary>
public sealed record OpeningRequest(IReadOnlyList<ReceiptLineInput>? Lines);

public sealed record RejectionRequest(string? Reason);

public sealed record OpeningListResponse(IReadOnlyList<OpeningResponse> Items);

public sealed record OpeningResponse : ISiteScoped
{
    public required Guid? SiteId { get; init; }

    public required Guid Id { get; init; }

    public required string Status { get; init; }

    public required IReadOnlyList<GoodsReceiptLineResponse> Lines { get; init; }

    [Sensitive(StockRules.CostField)]
    public decimal? Total { get; init; }

    public required string Currency { get; init; }

    public required DateTimeOffset SubmittedAt { get; init; }

    public string? SubmittedBy { get; init; }

    public DateTimeOffset? DecidedAt { get; init; }

    public string? DecidedBy { get; init; }

    public string? Reason { get; init; }

    public Guid? ReceiptId { get; init; }

    public static OpeningResponse Of(StoreOpening stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var (opening, siteId) = stored;
        return new()
        {
            SiteId = siteId,
            Id = opening.Id.Value,
            Status = opening.Status.ToString().ToLowerInvariant(),
            Lines = [.. opening.Lines.Select(line => GoodsReceiptLineResponse.Of(line, siteId))],
            Total = opening.Total,
            Currency = opening.Currency,
            SubmittedAt = opening.SubmittedAt,
            SubmittedBy = opening.SubmittedBy,
            DecidedAt = opening.DecidedAt,
            DecidedBy = opening.DecidedBy,
            Reason = opening.Reason,
            ReceiptId = opening.ReceiptId?.Value,
        };
    }
}
