using System.Text.Json;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Inventory.Domain;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.Inventory.Application;

/// <summary>A signed delivery and what became of it.</summary>
public sealed record DeliveryWaiting(WaitingDelivery Waiting, SignedDelivery Delivery);

/// <summary>Persistence port of signed deliveries (append-only) and those that wait for a price, in the caller's unit of work.</summary>
public interface ISignedDeliveryStore
{
    /// <summary>Joins the upload's transaction.</summary>
    Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken);

    Task<SignedDelivery?> FindAsync(SignedDeliveryId id, CancellationToken cancellationToken);

    /// <summary>The store's signed deliveries, those that wait first, newest first.</summary>
    Task<IReadOnlyList<DeliveryWaiting>> ListAsync(WarehouseId store, CancellationToken cancellationToken);

    /// <summary>One of them, tracked so that settling changes it.</summary>
    Task<DeliveryWaiting?> FindWaitingAsync(SignedDeliveryId id, CancellationToken cancellationToken);

    void Add(SignedDelivery delivery);

    void Add(WaitingDelivery waiting);
}

/// <summary>What a signed delivery touches of the company: its stores and its items.</summary>
public sealed class DeliveredGoods(IWarehouseStore stores, IStockItemStore items)
{
    public IWarehouseStore Stores => stores;

    /// <summary>
    /// The items have had stock from now on: the price comes days later, and the packs that were signed for have to be worth
    /// the same then (ADR-0057 §7). An item the company does not have is left for whoever prices the delivery.
    /// </summary>
    public async Task MarkStockedAsync(IReadOnlyList<IssueLineInput> lines, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lines);
        foreach (var id in lines.Select(line => line.ItemId).Distinct())
        {
            (await items.FindAsync(new StockItemId(id), cancellationToken).ConfigureAwait(false))?.MarkStocked(clock);
        }
    }
}

/// <summary>
/// <c>inventory.delivery.record.v1</c> (US-P5-INV-04 AC1; ADR-0059 §11): goods taken in on the store tablet. A delivery
/// note often has no price, so nothing is posted: the delivery is kept and waits for someone to price it. Refused for
/// good are only a wrong shape, an envelope bound to another record or that Trust refuses, a store the company does not
/// have, and an ID used again with other content.
/// </summary>
public sealed class RecordSignedDelivery(ISignedDeliveryStore deliveries, DeliveredGoods goods, IStockStore stock, TabletEvidence evidence, TimeProvider clock) : ISyncCommandHandler
{
    public const string Name = "inventory.delivery.record.v1";

    public static readonly HandlerOutcome.Rejected Invalid = new("inventory.delivery_record_invalid", Retryable: false);

    public static readonly HandlerOutcome.Rejected Exists = new("inventory.delivery_record_exists", Retryable: false);

    public string Type => Name;

    public async Task<HandlerOutcome> HandleAsync(VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (record, payload, problem) = Bind(command);
        if (record is null || payload is null)
        {
            return problem!;
        }

        await deliveries.JoinAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (await deliveries.FindAsync(new SignedDeliveryId(record.DeliveryId), cancellationToken).ConfigureAwait(false) is { } stored)
        {
            return stored.EnvelopeId == payload.EnvelopeId() && stored.RecordHash == payload.RecordHash() ? OutcomeOf(stored) : Exists;
        }

        if (await goods.Stores.FindAsync(new WarehouseId(record.WarehouseId), cancellationToken).ConfigureAwait(false) is not { } store)
        {
            return RecordSignedIssue.StoreUnknown;
        }

        return await evidence.RecordAsync(command, transaction, [payload], cancellationToken).ConfigureAwait(false) is { } refused
            ? refused
            : await KeepAsync(store, (record, payload), command, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HandlerOutcome> KeepAsync(Warehouse store, (SignedDeliveryRecord Record, SignedPayload Payload) bound, VerifiedCommand command, CancellationToken cancellationToken)
    {
        var (record, payload) = bound;
        var flags = await evidence.KeeperFlagsAsync(payload.SignerId(), new HandedOver(command.SiteId, record.At), store, cancellationToken).ConfigureAwait(false);
        var arrival = new SignedArrival(command.SiteId, command.DeviceId, command.CommandId, payload.RecordHash()!);
        var kept = SignedDelivery.Keep(clock, (store.TenantId, new SignedDeliveryId(record.DeliveryId)), record.Content(), new DeliveryEvidence((payload.SignerId(), payload.EnvelopeId()), arrival, flags));
        deliveries.Add(kept);
        deliveries.Add(WaitingDelivery.Open(kept));
        await goods.MarkStockedAsync(kept.Lines, clock, cancellationToken).ConfigureAwait(false);
        return await stock.TrySaveAsync(cancellationToken).ConfigureAwait(false)
            ? OutcomeOf(kept)
            : throw new InvalidOperationException($"Signed delivery {record.DeliveryId} was not kept.");
    }

    private static HandlerOutcome OutcomeOf(SignedDelivery delivery) =>
        delivery.Flags.Count == 0 ? new HandlerOutcome.Accepted(delivery.Id.Value) : new HandlerOutcome.Conflict(delivery.Id.Value, delivery.Flags);

    /// <summary>The record and its envelope, bound to each other; a final rejection when either is not right.</summary>
    private static (SignedDeliveryRecord? Record, SignedPayload? Payload, HandlerOutcome.Rejected? Problem) Bind(VerifiedCommand command)
    {
        if (RecordIn(command.Payload) is not { } record)
        {
            return (null, null, Invalid);
        }

        var (payload, problem) = SignedPayloads.Read(command.Payload, new SignedRecordKey(SignedDeliveryRecord.Type, record.DeliveryId, 1));
        return payload is null
            ? (null, null, problem == SignedPayloadProblem.EnvelopeMismatch ? RecordSignedIssue.EnvelopeMismatch : Invalid)
            : (record, payload, null);
    }

    private static SignedDeliveryRecord? RecordIn(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("record", out var json) ? SignedDeliveryRecord.Read(json) : null;
}
