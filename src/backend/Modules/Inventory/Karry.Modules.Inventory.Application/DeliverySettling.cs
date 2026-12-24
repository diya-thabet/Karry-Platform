using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Application;

/// <summary>The prices of a signed delivery, one for each of its lines.</summary>
public sealed record PriceDeliveryRequest
{
    public IReadOnlyList<DeliveryLinePrice>? Lines { get; init; }
}

/// <summary>A store's signed deliveries, the names of who signed, by user ID, and the receipts already posted for the same paper, by delivery.</summary>
public sealed record StoreDeliveries(IReadOnlyList<DeliveryWaiting> Items, IReadOnlyDictionary<Guid, string> Names, ILookup<SignedDeliveryId, string> SamePaper);

/// <summary>Goods signed for on the store tablet (ADR-0059 §11): priced, and then received as any other; or closed with a reason.</summary>
public sealed class DeliverySettling(ISignedDeliveryStore deliveries, IStockStore stock, ReceiptPoster poster, StockAccess access, SignerDirectory people, SiteDays days, TimeProvider clock)
{
    /// <summary>Closing leaves goods out of the ledger, so it takes who approves corrections.</summary>
    private static readonly (string Permission, Error Refusal) Closers = (InventoryPermissions.StockApproveAdjustment, WaitingDelivery.Forbidden);

    public async Task<Result<StoreDeliveries>> ListAsync(WarehouseId warehouse, CancellationToken cancellationToken)
    {
        var store = await access.ReadingAsync(warehouse, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess ? await DescribedAsync(await deliveries.ListAsync(warehouse, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false) : store.Error;
    }

    /// <summary>Receives it at these prices, on the day it was signed for.</summary>
    public async Task<Result<StoreDeliveries>> PostAsync(WarehouseId warehouse, SignedDeliveryId id, PriceDeliveryRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var store = await access.ReceivingAsync(warehouse, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess
            ? await stock.PostingAsync(() => PostOneAsync(store.Value, id, request.Lines ?? [], cancellationToken), cancellationToken).ConfigureAwait(false)
            : store.Error;
    }

    public async Task<Result<StoreDeliveries>> CloseAsync(WarehouseId warehouse, SignedDeliveryId id, string? reason, CancellationToken cancellationToken)
    {
        var store = await access.DecidingAsync(warehouse, Closers, cancellationToken).ConfigureAwait(false);
        return store.IsSuccess
            ? await stock.PostingAsync(() => CloseOneAsync(store.Value, id, reason, cancellationToken), cancellationToken).ConfigureAwait(false)
            : store.Error;
    }

    private async Task<Result<StoreDeliveries>> PostOneAsync(Warehouse store, SignedDeliveryId id, IReadOnlyList<DeliveryLinePrice> prices, CancellationToken cancellationToken)
    {
        if (await FindAsync(store, id, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return WaitingDelivery.NotFound;
        }

        if (found.Waiting.Status != WaitingDeliveryStatus.Open)
        {
            return WaitingDelivery.NotOpen;
        }

        var lines = WaitingDelivery.Priced(found.Delivery.Lines, prices);
        if (!lines.IsSuccess)
        {
            return lines.Error;
        }

        var receipt = await ReceivedAsync(store, found.Delivery, lines.Value, cancellationToken).ConfigureAwait(false);
        if (!receipt.IsSuccess)
        {
            stock.Forget();
            return receipt.Error;
        }

        found.Waiting.Post(clock, receipt.Value.Id, access.Subject);
        return await SavedAsync(found, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<GoodsReceipt>> ReceivedAsync(Warehouse store, SignedDelivery delivery, IReadOnlyList<ReceiptLineInput> lines, CancellationToken cancellationToken)
    {
        var counted = await poster.CountAsync(store, lines, markStocked: true, cancellationToken).ConfigureAwait(false);
        if (!counted.IsSuccess)
        {
            return counted.Error;
        }

        // A tablet whose clock ran ahead did not take goods in tomorrow.
        var (day, today) = (await days.DayOfAsync(store, delivery.SignedAt, cancellationToken).ConfigureAwait(false), await days.DayOfAsync(store, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false));
        var header = new ReceiptHeader { Supplier = delivery.Supplier, Reference = delivery.Reference, Note = delivery.Note, ReceivedOn = day < today ? day : today }.Checked(today);
        return header.IsSuccess
            ? await poster.PostAsync(store, header.Value, (counted.Value, new ReceiptOrigin(SignedDeliveryId: delivery.Id)), cancellationToken).ConfigureAwait(false)
            : header.Error;
    }

    private async Task<Result<StoreDeliveries>> CloseOneAsync(Warehouse store, SignedDeliveryId id, string? reason, CancellationToken cancellationToken)
    {
        if (await FindAsync(store, id, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return WaitingDelivery.NotFound;
        }

        if (access.Subject is not { } subject)
        {
            return WaitingDelivery.Forbidden;
        }

        if (await people.Accounts.FieldAccountOfAsync(subject, cancellationToken).ConfigureAwait(false) == found.Delivery.SignerId)
        {
            return WaitingDelivery.ClosedBySigner;
        }

        var closed = found.Waiting.Close(clock, reason, subject);
        return closed.IsSuccess ? await SavedAsync(found, cancellationToken).ConfigureAwait(false) : closed.Error;
    }

    private async Task<DeliveryWaiting?> FindAsync(Warehouse store, SignedDeliveryId id, CancellationToken cancellationToken) =>
        await deliveries.FindWaitingAsync(id, cancellationToken).ConfigureAwait(false) is { } found && found.Waiting.WarehouseId == store.Id ? found : null;

    private async Task<Result<StoreDeliveries>> SavedAsync(DeliveryWaiting settled, CancellationToken cancellationToken) =>
        await stock.TrySaveAsync(cancellationToken).ConfigureAwait(false) ? await DescribedAsync([settled], cancellationToken).ConfigureAwait(false) : RecordVersions.Conflict;

    private async Task<StoreDeliveries> DescribedAsync(IReadOnlyList<DeliveryWaiting> items, CancellationToken cancellationToken)
    {
        Guid[] signers = [.. items.Select(one => one.Delivery.SignerId).Distinct()];
        return new(items, await people.Names.ByIdAsync(signers, cancellationToken).ConfigureAwait(false), await SamePaperAsync(items, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>For those that wait: the store's receipts of the same supplier and paper, so that goods typed in the portal meanwhile are not counted twice.</summary>
    private async Task<ILookup<SignedDeliveryId, string>> SamePaperAsync(IReadOnlyList<DeliveryWaiting> items, CancellationToken cancellationToken)
    {
        SignedDelivery[] waiting = [.. items.Where(one => one.Waiting.Status == WaitingDeliveryStatus.Open).Select(one => one.Delivery)];
        var receipts = waiting.Length == 0 ? [] : await stock.ReceiptsAsync(waiting[0].WarehouseId, cancellationToken).ConfigureAwait(false);
        return waiting
            .SelectMany(delivery => receipts.Where(receipt => receipt.Header.IsSamePaperAs(new(delivery.Supplier, delivery.Reference, delivery.Note))), (delivery, receipt) => (delivery.Id, receipt.Number))
            .ToLookup(pair => pair.Id, pair => pair.Number.ToString());
    }
}
