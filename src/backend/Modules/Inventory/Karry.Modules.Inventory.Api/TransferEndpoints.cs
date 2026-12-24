using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Inventory.Api;

/// <summary>Goods from one store to another: prepared, dispatched and received (US-P5-INV-09, INV-10).</summary>
internal static class TransferEndpoints
{
    private const string Transfers = "/transfers";

    private const string One = Transfers + "/{transferId:guid}";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        Reading(endpoints.MapGet(Transfers, ListAsync), InventoryPermissions.StockRead, "ListStockTransfers");
        Reading(endpoints.MapGet(One, GetAsync), InventoryPermissions.StockRead, "GetStockTransfer");
        Reading(endpoints.MapGet("/warehouses/{warehouseId:guid}/transfer-destinations", DestinationsAsync), InventoryPermissions.StockTransfer, "ListTransferDestinations");
        Writing(endpoints.MapPost(Transfers, PrepareAsync), InventoryPermissions.StockTransfer, "PrepareStockTransfer").RequiresFeature(Features.InventoryMultiStore);

        // Finished whatever the plan has become since it was prepared (ADR-0060 §11).
        Writing(endpoints.MapPost(One + "/cancel", CancelAsync), InventoryPermissions.StockTransfer, "CancelStockTransfer").RequiresFeature(Features.Inventory);
        Writing(endpoints.MapPost(One + "/dispatch", DispatchAsync), InventoryPermissions.StockTransfer, "DispatchStockTransfer").RequiresFeature(Features.Inventory);
        Writing(endpoints.MapPost(One + "/receive", ReceiveAsync), InventoryPermissions.StockReceive, "ReceiveStockTransfer").RequiresFeature(Features.Inventory);
    }

    private static void Reading(RouteHandlerBuilder endpoint, string permission, string name) => endpoint
        .RequirePermission(permission)
        .RequiresFeature(Features.Inventory)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithName(name);

    private static RouteHandlerBuilder Writing(RouteHandlerBuilder endpoint, string permission, string name) => endpoint
        .RequirePermission(permission)
        .RequireIdempotencyKey()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .WithName(name);

    private static async Task<Results<Ok<StockTransferListResponse>, ProblemHttpResult>> ListAsync(
        Guid warehouseId, [FromServices] TransferView view, CancellationToken cancellationToken)
    {
        var result = await view.ListAsync(new WarehouseId(warehouseId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new StockTransferListResponse([.. result.Value.Select(StockTransferResponse.Of)])) : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<StockTransferResponse>, ProblemHttpResult>> GetAsync(
        Guid transferId, [FromServices] TransferView view, CancellationToken cancellationToken) =>
        Answer(await view.GetAsync(new StockTransferId(transferId), cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Ok<TransferDestinationListResponse>, ProblemHttpResult>> DestinationsAsync(
        Guid warehouseId, [FromServices] TransferParties parties, CancellationToken cancellationToken)
    {
        var result = await parties.DestinationsAsync(new WarehouseId(warehouseId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new TransferDestinationListResponse(result.Value)) : result.Error.ToProblem();
    }

    private static async Task<Results<Created<StockTransferResponse>, ProblemHttpResult>> PrepareAsync(
        StockTransferRequest request, [FromServices] TransferPreparing preparing, CancellationToken cancellationToken)
    {
        var result = await preparing.PrepareAsync(request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/inventory/transfers/{result.Value.Transfer.Id}", StockTransferResponse.Of(result.Value))
            : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<StockTransferResponse>, ProblemHttpResult>> CancelAsync(
        Guid transferId, [FromServices] TransferMoving moving, CancellationToken cancellationToken) =>
        Answer(await moving.CancelAsync(new StockTransferId(transferId), cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Ok<StockTransferResponse>, ProblemHttpResult>> DispatchAsync(
        Guid transferId, [FromServices] TransferMoving moving, CancellationToken cancellationToken) =>
        Answer(await moving.DispatchAsync(new StockTransferId(transferId), cancellationToken).ConfigureAwait(false));

    private static async Task<Results<Ok<StockTransferResponse>, ProblemHttpResult>> ReceiveAsync(
        Guid transferId, TransferReceiptRequest request, [FromServices] TransferMoving moving, CancellationToken cancellationToken) =>
        Answer(await moving.ReceiveAsync(new StockTransferId(transferId), request, cancellationToken).ConfigureAwait(false));

    private static Results<Ok<StockTransferResponse>, ProblemHttpResult> Answer(Result<StoreTransfer> result) =>
        result.IsSuccess ? TypedResults.Ok(StockTransferResponse.Of(result.Value)) : result.Error.ToProblem();
}

public sealed record StockTransferListResponse(IReadOnlyList<StockTransferResponse> Items);

public sealed record TransferDestinationListResponse(IReadOnlyList<TransferDestination> Items);

public sealed record StockTransferLineResponse : ISiteScoped
{
    /// <summary>The site the transfer is seen from: masking reads it on each object.</summary>
    public required Guid? SiteId { get; init; }

    public required Guid ItemId { get; init; }

    public required string ItemCode { get; init; }

    /// <summary>In the item's base unit.</summary>
    public required decimal Quantity { get; init; }

    public required string Unit { get; init; }

    /// <summary>What it was worth when it left; none before that.</summary>
    [Sensitive(StockRules.CostField)]
    public decimal? Value { get; init; }

    /// <summary>The sender's bin it is taken from.</summary>
    public Guid? BinId { get; init; }

    public string? Lot { get; init; }

    public required IReadOnlyList<string> Serials { get; init; }
}

public sealed record StockTransferResponse : ISiteScoped
{
    public required Guid? SiteId { get; init; }

    public required Guid Id { get; init; }

    public required string Number { get; init; }

    /// <summary><c>prepared</c>, <c>cancelled</c>, <c>dispatched</c> or <c>received</c>.</summary>
    public required string Status { get; init; }

    public required Guid FromWarehouseId { get; init; }

    public required string FromName { get; init; }

    public required Guid ToWarehouseId { get; init; }

    public required string ToName { get; init; }

    public string? Carrier { get; init; }

    public string? Vehicle { get; init; }

    public string? Driver { get; init; }

    public required DateOnly ExpectedOn { get; init; }

    public string? Note { get; init; }

    public required IReadOnlyList<StockTransferLineResponse> Lines { get; init; }

    public required string Currency { get; init; }

    [Sensitive(StockRules.CostField)]
    public decimal? Total { get; init; }

    public required DateTimeOffset PreparedAt { get; init; }

    public string? PreparedBy { get; init; }

    public DateTimeOffset? DispatchedAt { get; init; }

    public string? DispatchedBy { get; init; }

    public DateTimeOffset? ReceivedAt { get; init; }

    public string? ReceivedBy { get; init; }

    public DateTimeOffset? CancelledAt { get; init; }

    public string? CancelledBy { get; init; }

    public static StockTransferResponse Of(StoreTransfer seen)
    {
        ArgumentNullException.ThrowIfNull(seen);
        var transfer = seen.Transfer;
        return new()
        {
            SiteId = seen.SiteId,
            Id = transfer.Id.Value,
            Number = transfer.Number.ToString(),
            Status = transfer.Status.ToString().ToLowerInvariant(),
            FromWarehouseId = transfer.FromId.Value,
            FromName = seen.FromName,
            ToWarehouseId = transfer.ToId.Value,
            ToName = seen.ToName,
            Carrier = transfer.Header.Carrier,
            Vehicle = transfer.Header.Vehicle,
            Driver = transfer.Header.Driver,
            ExpectedOn = transfer.Header.ExpectedOn,
            Note = transfer.Header.Note,
            Lines = [.. transfer.Lines.Select(line => new StockTransferLineResponse
            {
                SiteId = seen.SiteId,
                ItemId = line.ItemId,
                ItemCode = line.ItemCode,
                Quantity = line.Quantity,
                Unit = line.Unit,
                Value = transfer.DispatchedAt is null ? null : line.Value,
                BinId = line.BinId,
                Lot = line.Lot,
                Serials = line.Serials,
            })],
            Currency = transfer.Currency,
            Total = transfer.Total,
            PreparedAt = transfer.PreparedAt,
            PreparedBy = transfer.PreparedBy,
            DispatchedAt = transfer.DispatchedAt,
            DispatchedBy = transfer.DispatchedBy,
            ReceivedAt = transfer.ReceivedAt,
            ReceivedBy = transfer.ReceivedBy,
            CancelledAt = transfer.CancelledAt,
            CancelledBy = transfer.CancelledBy,
        };
    }
}
