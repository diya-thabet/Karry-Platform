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

/// <summary>Goods signed for on the store tablet, which wait for their prices (US-P5-INV-04, ADR-0059 §11).</summary>
internal static class SignedDeliveryEndpoints
{
    private const string Deliveries = "/warehouses/{warehouseId:guid}/signed-deliveries";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Deliveries, ListAsync)
            .RequirePermission(InventoryPermissions.StockRead)
            .RequiresFeature(Features.Inventory)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ListSignedDeliveries");
        Settling(endpoints.MapPost(Deliveries + "/{signedDeliveryId:guid}/post", PostAsync), InventoryPermissions.StockReceive, "PostSignedDelivery");
        Settling(endpoints.MapPost(Deliveries + "/{signedDeliveryId:guid}/close", CloseAsync), InventoryPermissions.StockApproveAdjustment, "CloseSignedDelivery");
    }

    private static void Settling(RouteHandlerBuilder endpoint, string permission, string name) => endpoint
        .RequirePermission(permission)
        .RequiresFeature(Features.Inventory)
        .RequireIdempotencyKey()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .WithName(name);

    private static async Task<Results<Ok<SignedDeliveryListResponse>, ProblemHttpResult>> ListAsync(
        Guid warehouseId, [FromServices] DeliverySettling settling, CancellationToken cancellationToken)
    {
        var result = await settling.ListAsync(new WarehouseId(warehouseId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new SignedDeliveryListResponse(SignedDeliveryResponse.Of(result.Value))) : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<SignedDeliveryResponse>, ProblemHttpResult>> PostAsync(
        [AsParameters] SignedDeliveryRoute route, PriceDeliveryRequest request, [FromServices] DeliverySettling settling, CancellationToken cancellationToken) =>
        Answer(await settling.PostAsync(route.Store, route.Delivery, request, cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Ok<SignedDeliveryResponse>, ProblemHttpResult>> CloseAsync(
        [AsParameters] SignedDeliveryRoute route, RejectionRequest request, [FromServices] DeliverySettling settling, CancellationToken cancellationToken) =>
        Answer(await settling.CloseAsync(route.Store, route.Delivery, request.Reason, cancellationToken).ConfigureAwait(false));

    private static Results<Ok<SignedDeliveryResponse>, ProblemHttpResult> Answer(Result<StoreDeliveries> result) =>
        result.IsSuccess ? TypedResults.Ok(SignedDeliveryResponse.Of(result.Value).Single()) : result.Error.ToProblem();
}

/// <summary>The store and the signed delivery a route names.</summary>
internal sealed record SignedDeliveryRoute(Guid WarehouseId, Guid SignedDeliveryId)
{
    public WarehouseId Store => new(WarehouseId);

    public SignedDeliveryId Delivery => new(SignedDeliveryId);
}

public sealed record SignedDeliveryListResponse(IReadOnlyList<SignedDeliveryResponse> Items);

/// <summary>Goods as they were signed for, and how the delivery was settled. The prices are on the receipt.</summary>
public sealed record SignedDeliveryResponse
{
    public required Guid Id { get; init; }

    /// <summary><c>open</c> (it waits for its prices), <c>posted</c> or <c>closed</c>.</summary>
    public required string Status { get; init; }

    public required string Supplier { get; init; }

    public required string Reference { get; init; }

    public string? Note { get; init; }

    /// <summary>As they were signed; a price names a line by its place here, from 0.</summary>
    public required IReadOnlyList<IssueLineInput> Lines { get; init; }

    public required IReadOnlyList<string> Flags { get; init; }

    public required DateTimeOffset SignedAt { get; init; }

    public required IssueSignerResponse Signer { get; init; }

    /// <summary>While it waits: the numbers of the store's receipts of the same supplier and paper, maybe the same goods.</summary>
    public required IReadOnlyList<string> SamePaper { get; init; }

    public DateTimeOffset? SettledAt { get; init; }

    public string? SettledBy { get; init; }

    public Guid? ReceiptId { get; init; }

    public string? ClosedFor { get; init; }

    public static IReadOnlyList<SignedDeliveryResponse> Of(StoreDeliveries listed)
    {
        ArgumentNullException.ThrowIfNull(listed);
        return [.. listed.Items.Select(one => new SignedDeliveryResponse
        {
            Id = one.Delivery.Id.Value,
            Status = one.Waiting.Status.ToString().ToLowerInvariant(),
            Supplier = one.Delivery.Supplier,
            Reference = one.Delivery.Reference,
            Note = one.Delivery.Note,
            Lines = one.Delivery.Lines,
            Flags = one.Delivery.Flags,
            SignedAt = one.Delivery.SignedAt,
            Signer = new(one.Delivery.SignerId, listed.Names.GetValueOrDefault(one.Delivery.SignerId) ?? string.Empty),
            SamePaper = [.. listed.SamePaper[one.Delivery.Id]],
            SettledAt = one.Waiting.SettledAt,
            SettledBy = one.Waiting.SettledBy,
            ReceiptId = one.Waiting.ReceiptId?.Value,
            ClosedFor = one.Waiting.ClosedFor,
        })];
    }
}
