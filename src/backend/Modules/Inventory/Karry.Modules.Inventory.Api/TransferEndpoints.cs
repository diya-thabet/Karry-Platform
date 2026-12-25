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

/// <summary>Goods from one store to another: prepared, dispatched, received and settled (US-P5-INV-09, INV-10).</summary>
internal static class TransferEndpoints
{
    private const string Transfers = "/transfers";

    private const string One = Transfers + "/{transferId:guid}";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        Reading(endpoints.MapGet(Transfers, ListAsync), (InventoryPermissions.StockRead, "ListStockTransfers"));
        Reading(endpoints.MapGet(One, GetAsync), (InventoryPermissions.StockRead, "GetStockTransfer"));
        Reading(endpoints.MapGet("/warehouses/{warehouseId:guid}/transfer-destinations", DestinationsAsync), (InventoryPermissions.StockTransfer, "ListTransferDestinations"));
        Writing(endpoints.MapPost(Transfers, PrepareAsync), (InventoryPermissions.StockTransfer, "PrepareStockTransfer")).RequiresFeature(Features.InventoryMultiStore);

        // Finished whatever the plan has become since it was prepared (ADR-0060 §11).
        Writing(endpoints.MapPost(One + "/cancel", CancelAsync), (InventoryPermissions.StockTransfer, "CancelStockTransfer")).RequiresFeature(Features.Inventory);
        Writing(endpoints.MapPost(One + "/dispatch", DispatchAsync), (InventoryPermissions.StockTransfer, "DispatchStockTransfer")).RequiresFeature(Features.Inventory);
        Writing(endpoints.MapPost(One + "/receive", ReceiveAsync), (InventoryPermissions.StockReceive, "ReceiveStockTransfer")).RequiresFeature(Features.Inventory);
        Writing(endpoints.MapPost(One + "/settle", SettleAsync), (InventoryPermissions.TransfersSettle, "SettleStockTransfer")).RequiresFeature(Features.Inventory);
    }

    private static void Reading(RouteHandlerBuilder endpoint, (string Permission, string Name) known) => endpoint
        .RequirePermission(known.Permission)
        .RequiresFeature(Features.Inventory)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .WithName(known.Name);

    private static RouteHandlerBuilder Writing(RouteHandlerBuilder endpoint, (string Permission, string Name) known) => endpoint
        .RequirePermission(known.Permission)
        .RequireIdempotencyKey()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .WithName(known.Name);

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

    private static async Task<Results<Ok<StockTransferResponse>, ProblemHttpResult>> SettleAsync(
        Guid transferId, TransferSettlementInput request, [FromServices] TransferSettling settling, CancellationToken cancellationToken) =>
        Answer(await settling.SettleAsync(new StockTransferId(transferId), request, cancellationToken).ConfigureAwait(false));

    private static Results<Ok<StockTransferResponse>, ProblemHttpResult> Answer(Result<StoreTransfer> result) =>
        result.IsSuccess ? TypedResults.Ok(StockTransferResponse.Of(result.Value)) : result.Error.ToProblem();
}
