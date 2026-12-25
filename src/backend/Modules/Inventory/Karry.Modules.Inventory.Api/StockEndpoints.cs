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

/// <summary>What a store holds and what arrived in it, over HTTP (US-P5-INV-04, 08).</summary>
internal static class StockEndpoints
{
    private const string Store = "/warehouses/{warehouseId:guid}";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        Reading(endpoints.MapGet(Store + "/stock", HeldAsync), "ListStoreStock");
        Reading(endpoints.MapGet("/items/{stockItemId:guid}/serials", SerialsAsync), "ListItemSerials");
        Reading(endpoints.MapGet(Store + "/receipts", ListAsync), "ListGoodsReceipts");
        Reading(endpoints.MapGet(Store + "/receipts/{receiptId:guid}", GetAsync), "GetGoodsReceipt");
        endpoints.MapPost(Store + "/receipts", ReceiveAsync)
            .RequirePermission(InventoryPermissions.StockReceive)
            .RequiresFeature(Features.Inventory)
            .RequireIdempotencyKey()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("ReceiveGoods");
    }

    private static RouteHandlerBuilder Reading(RouteHandlerBuilder endpoint, string name) => endpoint
        .RequirePermission(InventoryPermissions.StockRead)
        .RequiresFeature(Features.Inventory)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithName(name);

    private static async Task<Results<Ok<StockListResponse>, ProblemHttpResult>> HeldAsync(
        Guid warehouseId, [FromServices] StockReceiving stock, CancellationToken cancellationToken)
    {
        var result = await stock.HeldAsync(new WarehouseId(warehouseId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Ok(new StockListResponse([.. result.Value.Select(StockResponse.Of)]))
            : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<SerialListResponse>, ProblemHttpResult>> SerialsAsync(
        Guid stockItemId, [FromServices] SerialFinder serials, CancellationToken cancellationToken, string? number = null)
    {
        var result = await serials.FindAsync(new StockItemId(stockItemId), number, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(new SerialListResponse(result.Value.InStore, result.Value.OnRoad)) : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<GoodsReceiptListResponse>, ProblemHttpResult>> ListAsync(
        Guid warehouseId, [FromServices] StockReceiving stock, CancellationToken cancellationToken)
    {
        var result = await stock.ReceiptsAsync(new WarehouseId(warehouseId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Ok(new GoodsReceiptListResponse([.. result.Value.Select(GoodsReceiptResponse.Of)]))
            : result.Error.ToProblem();
    }

    private static async Task<Results<Ok<GoodsReceiptResponse>, ProblemHttpResult>> GetAsync(
        Guid warehouseId, Guid receiptId, [FromServices] StockReceiving stock, CancellationToken cancellationToken)
    {
        var result = await stock.ReceiptAsync(new WarehouseId(warehouseId), new GoodsReceiptId(receiptId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(GoodsReceiptResponse.Of(result.Value)) : result.Error.ToProblem();
    }

    private static async Task<Results<Created<GoodsReceiptResponse>, ProblemHttpResult>> ReceiveAsync(
        Guid warehouseId, ReceiptInput request, [FromServices] StockReceiving stock, CancellationToken cancellationToken)
    {
        var result = await stock.ReceiveAsync(new WarehouseId(warehouseId), request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? TypedResults.Created($"/api/v1/inventory/warehouses/{warehouseId}/receipts/{result.Value.Receipt.Id}", GoodsReceiptResponse.Of(result.Value))
            : result.Error.ToProblem();
    }
}

/// <summary>The pieces in the stores the caller sees, and those on the road between two stores.</summary>
public sealed record SerialListResponse(IReadOnlyList<FoundSerial> Items, IReadOnlyList<SerialOnRoad> OnRoad);

/// <summary>How much of a lot the store holds, in the item's base unit.</summary>
public sealed record LotResponse(string Lot, decimal Quantity);

/// <summary>How much of an item a bin holds, in one lot or none.</summary>
public sealed record PlacedResponse(string Bin, string? Lot, decimal Quantity);

public sealed record StockListResponse(IReadOnlyList<StockResponse> Items);

/// <summary>What a store holds of an item, with its weighted average cost.</summary>
public sealed record StockResponse : ISiteScoped
{
    public required Guid? SiteId { get; init; }

    public required Guid ItemId { get; init; }

    public required string Code { get; init; }

    public required string Name { get; init; }

    public required decimal Quantity { get; init; }

    public required string Unit { get; init; }

    [Sensitive(StockRules.CostField)]
    public decimal? AverageCost { get; init; }

    [Sensitive(StockRules.CostField)]
    public decimal? Value { get; init; }

    public required string Currency { get; init; }

    /// <summary>For an item followed by lot.</summary>
    public required IReadOnlyList<LotResponse> Lots { get; init; }

    /// <summary>Where it is put, when the store has bins.</summary>
    public required IReadOnlyList<PlacedResponse> Placed { get; init; }

    public static StockResponse Of(StockLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var (balance, item, siteId) = line;
        return new()
        {
            SiteId = siteId,
            ItemId = balance.ItemId.Value,
            Code = item.Code,
            Name = item.Sheet.Name,
            Quantity = balance.Quantity,
            Unit = balance.Unit,
            AverageCost = balance.AverageCost,
            Value = balance.Value,
            Currency = balance.Currency,
            Lots = [.. line.Lots.Select(lot => new LotResponse(lot.Lot, lot.Quantity))],
            Placed = [.. line.Placed.Select(placed => new PlacedResponse(placed.Bin, placed.Lot, placed.Quantity))],
        };
    }
}

/// <summary>A line as it was received, with what was counted and what it cost.</summary>
public sealed record GoodsReceiptLineResponse : ISiteScoped
{
    /// <summary>The store's site: masking reads it on each object, not on the receipt around it.</summary>
    public required Guid? SiteId { get; init; }

    public required Guid ItemId { get; init; }

    public required string ItemCode { get; init; }

    /// <summary>What was counted: of the item's base unit, or of <see cref="Pack"/>.</summary>
    public required decimal EnteredQuantity { get; init; }

    public string? Pack { get; init; }

    public required decimal Quantity { get; init; }

    public required string Unit { get; init; }

    [Sensitive(StockRules.CostField)]
    public decimal? UnitPrice { get; init; }

    [Sensitive(StockRules.CostField)]
    public decimal? Value { get; init; }

    public string? Lot { get; init; }

    public required IReadOnlyList<string> Serials { get; init; }

    public Guid? BinId { get; init; }

    public static GoodsReceiptLineResponse Of(ReceiptLine line, Guid siteId)
    {
        ArgumentNullException.ThrowIfNull(line);
        return new()
        {
            SiteId = siteId,
            ItemId = line.ItemId,
            ItemCode = line.ItemCode,
            EnteredQuantity = line.Entered.Quantity,
            Pack = line.Entered.Pack,
            Quantity = line.Quantity,
            Unit = line.Unit,
            UnitPrice = line.Entered.UnitPrice,
            Value = line.Value,
            Lot = line.Lot,
            Serials = line.Serials,
            BinId = line.BinId,
        };
    }
}

public sealed record GoodsReceiptListResponse(IReadOnlyList<GoodsReceiptResponse> Items);

public sealed record GoodsReceiptResponse : ISiteScoped
{
    public required Guid? SiteId { get; init; }

    public required Guid Id { get; init; }

    public required string Number { get; init; }

    public required ReceiptHeader Header { get; init; }

    /// <summary>The delivery signed on the store tablet that this posts; null for one typed in the portal.</summary>
    public Guid? SignedDeliveryId { get; init; }

    public required IReadOnlyList<GoodsReceiptLineResponse> Lines { get; init; }

    [Sensitive(StockRules.CostField)]
    public decimal? Total { get; init; }

    public required string Currency { get; init; }

    public required DateTimeOffset PostedAt { get; init; }

    public static GoodsReceiptResponse Of(StoreReceipt stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var (receipt, siteId) = stored;
        return new()
        {
            SiteId = siteId,
            Id = receipt.Id.Value,
            Number = receipt.Number.ToString(),
            Header = receipt.Header,
            SignedDeliveryId = receipt.SignedDeliveryId?.Value,
            Lines = [.. receipt.Lines.Select(line => GoodsReceiptLineResponse.Of(line, siteId))],
            Total = receipt.Total,
            Currency = receipt.Currency,
            PostedAt = receipt.PostedAt,
        };
    }
}
