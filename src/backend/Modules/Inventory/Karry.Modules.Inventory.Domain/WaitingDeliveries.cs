using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Domain;

public enum WaitingDeliveryStatus
{
    Open = 1,

    /// <summary>Someone gave the prices, and the goods are in the stock.</summary>
    Posted = 2,

    /// <summary>Someone said why it will not be posted.</summary>
    Closed = 3,
}

/// <summary>What the office says of one signed line: its price, and which pieces came and where they are, all together.</summary>
public sealed record DeliveryLinePrice
{
    /// <summary>The signed line's place in the delivery, from 0.</summary>
    public int Line { get; init; }

    /// <summary>The price of one unit, or of one pack, as the line was counted.</summary>
    public decimal? UnitPrice { get; init; }

    public Guid? BinId { get; init; }

    public string? Lot { get; init; }

    public IReadOnlyList<string>? Serials { get; init; }
}

[EventType("inventory.waiting_delivery_posted.v1")]
[AuditSubject("signed_delivery", nameof(SignedDeliveryId))]
public sealed record WaitingDeliveryPosted(Guid SignedDeliveryId, Guid WarehouseId, Guid ReceiptId, string? Actor) : DomainEvent;

[EventType("inventory.waiting_delivery_closed.v1")]
[AuditSubject("signed_delivery", nameof(SignedDeliveryId))]
public sealed record WaitingDeliveryClosed(Guid SignedDeliveryId, Guid WarehouseId, string Reason, string? Actor) : DomainEvent;

/// <summary>
/// A signed delivery that waits for its prices (ADR-0059 §11): settled once, by a receipt or with a reason. Its
/// identifier is the signed delivery's; the prices are on the receipt only. Tenant-owned (RLS).
/// </summary>
public sealed class WaitingDelivery : AggregateRoot<SignedDeliveryId>, ITenantOwned
{
    public const int ReasonMaxLength = 500;

    public static readonly Error NotFound = Error.NotFound("inventory.waiting_delivery_not_found", "No such delivery waiting in this store.");

    public static readonly Error NotOpen = Error.Conflict("inventory.waiting_delivery_not_open", "This delivery has already been settled.");

    public static readonly Error ClosedBySigner = Error.Forbidden("inventory.waiting_delivery_signer", "A delivery is closed by someone who did not sign it.");

    public static readonly Error ReasonInvalid = Error.Validation("inventory.waiting_delivery_reason_invalid", "Give the reason, in at most 500 characters.");

    public static readonly Error LinesInvalid = Error.Validation("inventory.waiting_delivery_lines_invalid", "Price every line of this delivery, each once.");

    public static readonly Error Forbidden = Error.Forbidden("inventory.waiting_delivery_forbidden", "You do not close the deliveries of this store.");

    private WaitingDelivery(SignedDeliveryId id)
        : base(id)
    {
    }

    // EF Core
    private WaitingDelivery()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    public WaitingDeliveryStatus Status { get; private set; }

    public DateTimeOffset OpenedAt { get; private set; }

    public DateTimeOffset? SettledAt { get; private set; }

    public string? SettledBy { get; private set; }

    /// <summary>The receipt that put the goods in the stock.</summary>
    public GoodsReceiptId? ReceiptId { get; private set; }

    public string? ClosedFor { get; private set; }

    public static WaitingDelivery Open(SignedDelivery delivery)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        return new WaitingDelivery(delivery.Id)
        {
            TenantId = delivery.TenantId,
            WarehouseId = delivery.WarehouseId,
            Status = WaitingDeliveryStatus.Open,
            OpenedAt = delivery.ReceivedAt,
        };
    }

    /// <summary>The signed lines as a receipt takes them: the item, the quantity and the pack as signed, the rest as the office gives it.</summary>
    public static Result<IReadOnlyList<ReceiptLineInput>> Priced(IReadOnlyList<IssueLineInput> asSigned, IReadOnlyList<DeliveryLinePrice> prices)
    {
        ArgumentNullException.ThrowIfNull(asSigned);
        ArgumentNullException.ThrowIfNull(prices);
        // A list sent as JSON may hold null; each signed line is there exactly once when the places are 0, 1, 2 and so on.
        var places = prices.Select(one => one?.Line ?? -1).Order();
        if (!places.SequenceEqual(Enumerable.Range(0, asSigned.Count)))
        {
            return LinesInvalid;
        }

        return Result.Success<IReadOnlyList<ReceiptLineInput>>([.. prices.OrderBy(one => one.Line).Select((price, at) => new ReceiptLineInput
        {
            ItemId = asSigned[at].ItemId,
            Quantity = asSigned[at].Quantity,
            Pack = asSigned[at].Pack,
            UnitPrice = price.UnitPrice,
            Lot = price.Lot,
            Serials = price.Serials,
            BinId = price.BinId,
        })]);
    }

    /// <summary>The goods are in the stock with <paramref name="receipt"/>; the posting is the caller's.</summary>
    public Result<bool> Post(TimeProvider clock, GoodsReceiptId receipt, string? actor)
    {
        var settled = Settle(clock, WaitingDeliveryStatus.Posted, actor);
        if (!settled.IsSuccess)
        {
            return settled.Error;
        }

        ReceiptId = receipt;
        Raise(new WaitingDeliveryPosted(Id.Value, WarehouseId.Value, receipt.Value, actor) { OccurredAt = settled.Value });
        return true;
    }

    public Result<bool> Close(TimeProvider clock, string? reason, string? actor)
    {
        if (reason?.Trim() is not { Length: > 0 and <= ReasonMaxLength } why)
        {
            return ReasonInvalid;
        }

        var settled = Settle(clock, WaitingDeliveryStatus.Closed, actor);
        if (!settled.IsSuccess)
        {
            return settled.Error;
        }

        ClosedFor = why;
        Raise(new WaitingDeliveryClosed(Id.Value, WarehouseId.Value, why, actor) { OccurredAt = settled.Value });
        return true;
    }

    private Result<DateTimeOffset> Settle(TimeProvider clock, WaitingDeliveryStatus status, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status != WaitingDeliveryStatus.Open)
        {
            return NotOpen;
        }

        var at = clock.GetUtcNow();
        (Status, SettledAt, SettledBy) = (status, at, actor);
        return at;
    }
}
