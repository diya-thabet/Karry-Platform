using System.Globalization;
using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Domain;

public readonly record struct StockTransferId(Guid Value) : IEntityId<StockTransferId>
{
    public static StockTransferId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

public enum TransferStatus
{
    /// <summary>Written down; nothing has moved and nothing is reserved.</summary>
    Prepared = 1,

    Cancelled = 2,

    /// <summary>Out of the sender's stock, not yet in the receiver's.</summary>
    Dispatched = 3,

    Received = 4,
}

/// <summary>The number of a transfer, on its waybill: <c>TR-2026-0001</c>.</summary>
public readonly record struct TransferNumber(int Year, int Sequence)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"TR-{Year}-{Sequence:0000}");
}

/// <summary>Who carries it, and when it should arrive.</summary>
public sealed record TransferHeader
{
    public const int NameMaxLength = 120;

    public const int NoteMaxLength = 500;

    public static readonly Error Invalid = Error.Validation(
        "inventory.transfer_header_invalid", "The carrier, the vehicle and the driver have at most 120 characters each, and the note 500.");

    public string? Carrier { get; init; }

    public string? Vehicle { get; init; }

    public string? Driver { get; init; }

    public string? Note { get; init; }

    public required DateOnly ExpectedOn { get; init; }

    /// <summary>Without blanks around the texts, an empty one being none; or why it cannot be kept.</summary>
    public Result<TransferHeader> Tidy()
    {
        var tidy = this with { Carrier = Text(Carrier), Vehicle = Text(Vehicle), Driver = Text(Driver), Note = Text(Note) };
        var fits = new[] { tidy.Carrier, tidy.Vehicle, tidy.Driver }.All(name => name is null or { Length: <= NameMaxLength });
        return fits && (tidy.Note is null or { Length: <= NoteMaxLength }) ? tidy : Invalid;
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>A line of a transfer; its value is known once it has left the sender (ADR-0060 §2).</summary>
public sealed record TransferLine : IStockLine
{
    public required Guid ItemId { get; init; }

    public required string ItemCode { get; init; }

    public required IssueLineInput Entered { get; init; }

    /// <summary>In the item's base unit.</summary>
    public required decimal Quantity { get; init; }

    public required string Unit { get; init; }

    public decimal Value { get; init; }

    public string? Lot { get; init; }

    public IReadOnlyList<string> Serials { get; init; } = [];

    /// <summary>The bin it is taken from; on arrival, the bin it is put in.</summary>
    public Guid? BinId { get; init; }

    /// <summary>A line as it is prepared: a quantity of the item, followed as the item is. Whether the store holds it is asked at dispatch.</summary>
    public static Result<TransferLine> Prepare(StockItem item, IssueLineInput input)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(input);
        if (item.IsArchived)
        {
            return StockRules.ItemUnusable;
        }

        var batch = IssueRules.BatchOf(item.Sheet, input);
        if (!batch.IsSuccess)
        {
            return batch.Error;
        }

        var quantity = StockRules.BaseQuantity(item, input.Quantity, input.Pack);
        return quantity.IsSuccess
            ? new TransferLine
            {
                ItemId = item.Id.Value,
                ItemCode = item.Code,
                Entered = input,
                Quantity = quantity.Value,
                Unit = item.Sheet.Unit,
                Lot = batch.Value.Lot,
                Serials = batch.Value.Serials,
                BinId = input.BinId,
            }
            : quantity.Error;
    }

    /// <summary>A line as it left the sender, at what it was worth there.</summary>
    public static TransferLine Sent(IssueLine taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        return new()
        {
            ItemId = taken.ItemId,
            ItemCode = taken.ItemCode,
            Entered = taken.Entered,
            Quantity = taken.Quantity,
            Unit = taken.Unit,
            Value = taken.Value,
            Lot = taken.Lot,
            Serials = taken.Serials,
            BinId = taken.BinId,
        };
    }
}

/// <summary>The two stores of a transfer.</summary>
public sealed record TransferRoute(Warehouse From, Warehouse To);

/// <summary>What a transfer says when it is prepared.</summary>
public sealed record TransferContent
{
    public required TransferNumber Number { get; init; }

    public required TransferHeader Header { get; init; }

    public required string Currency { get; init; }

    public required IReadOnlyList<TransferLine> Lines { get; init; }
}

[EventType("inventory.transfer_prepared.v1")]
[AuditSubject("stock_transfer", nameof(TransferId))]
public sealed record TransferPrepared(Guid TransferId, Guid FromId, Guid ToId, TransferContent Content) : DomainEvent
{
    public string? Actor { get; init; }
}

[EventType("inventory.transfer_cancelled.v1")]
[AuditSubject("stock_transfer", nameof(TransferId))]
public sealed record TransferCancelled(Guid TransferId, string Number, string? Actor) : DomainEvent;

[EventType("inventory.transfer_dispatched.v1")]
[AuditSubject("stock_transfer", nameof(TransferId))]
public sealed record TransferDispatched(Guid TransferId, string Number, IReadOnlyList<TransferLine> Lines, string? Actor) : DomainEvent;

[EventType("inventory.transfer_received.v1")]
[AuditSubject("stock_transfer", nameof(TransferId))]
public sealed record TransferReceived(Guid TransferId, string Number, IReadOnlyList<TransferLine> Lines, string? Actor) : DomainEvent;

/// <summary>
/// Goods going from one store to another (US-P5-INV-09, ADR-0060): prepared, dispatched and received. While they are on
/// the road they are in <see cref="TransitEntry"/>, in neither store. Tenant-owned (RLS).
/// </summary>
public sealed class StockTransfer : AggregateRoot<StockTransferId>, ITenantOwned
{
    public static readonly Error NotFound = Error.NotFound("inventory.transfer_not_found", "No such transfer to or from your stores.");

    public static readonly Error Forbidden = Error.Forbidden("inventory.transfer_forbidden", "You do not send goods from this store.");

    public static readonly Error SameStore = Error.Validation("inventory.transfer_same_store", "A transfer goes from one store to another.");

    public static readonly Error DestinationUnusable = Error.Validation(
        "inventory.transfer_destination_unusable", "Choose a store of the company that is in use and is not a quarantine store.");

    public static readonly Error LinesInvalid = Error.Validation("inventory.transfer_lines_invalid", "A transfer has 1 to 100 lines.");

    public static readonly Error ExpectedInvalid = Error.Validation("inventory.transfer_expected_invalid", "The expected arrival is today or later.");

    public static readonly Error CurrencyDiffers = Error.Conflict(
        "inventory.transfer_currency_differs", "The two stores are valued in different currencies: goods cannot go from one to the other.");

    public static readonly Error NotPrepared = Error.Conflict("inventory.transfer_not_prepared", "This transfer has already left or was cancelled.");

    public static readonly Error NotOnRoad = Error.Conflict("inventory.transfer_not_on_road", "This transfer has not left yet, or has already been received.");

    public static readonly Error ReceiptLinesInvalid = Error.Validation("inventory.transfer_receipt_lines_invalid", "Give every line of the transfer once.");

    private StockTransfer(StockTransferId id)
        : base(id)
    {
    }

    // EF Core
    private StockTransfer()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public WarehouseId FromId { get; private set; }

    public WarehouseId ToId { get; private set; }

    public int Year { get; private set; }

    public int Sequence { get; private set; }

    public TransferNumber Number => new(Year, Sequence);

    public TransferHeader Header { get; private set; } = null!;

    public string Currency { get; private set; } = null!;

    public IReadOnlyList<TransferLine> Lines { get; private set; } = [];

    public TransferStatus Status { get; private set; }

    public DateTimeOffset PreparedAt { get; private set; }

    public string? PreparedBy { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public string? CancelledBy { get; private set; }

    public DateTimeOffset? DispatchedAt { get; private set; }

    public string? DispatchedBy { get; private set; }

    public DateTimeOffset? ReceivedAt { get; private set; }

    public string? ReceivedBy { get; private set; }

    /// <summary>What it was worth when it left; null before that.</summary>
    public decimal? Total => DispatchedAt is null ? null : Lines.Sum(line => line.Value);

    public static StockTransfer Prepare(TimeProvider clock, TransferRoute route, TransferContent content, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(content);
        var at = clock.GetUtcNow();
        var transfer = new StockTransfer(EntityId.New<StockTransferId>(clock))
        {
            TenantId = route.From.TenantId,
            FromId = route.From.Id,
            ToId = route.To.Id,
            Year = content.Number.Year,
            Sequence = content.Number.Sequence,
            Header = content.Header,
            Currency = content.Currency,
            Lines = content.Lines,
            Status = TransferStatus.Prepared,
            PreparedAt = at,
            PreparedBy = actor,
        };
        transfer.Raise(new TransferPrepared(transfer.Id.Value, route.From.Id.Value, route.To.Id.Value, content) { Actor = actor, OccurredAt = at });
        return transfer;
    }

    public Result<bool> Cancel(TimeProvider clock, string? actor) =>
        StepTo(TransferStatus.Cancelled, clock, at =>
        {
            (CancelledAt, CancelledBy) = (at, actor);
            return new TransferCancelled(Id.Value, Number.ToString(), actor) { OccurredAt = at };
        });

    /// <summary>It leaves, its lines at what the sender's stock says they are worth; the posting is the caller's.</summary>
    public Result<bool> Dispatch(TimeProvider clock, IReadOnlyList<IssueLine> taken, string? actor) =>
        StepTo(TransferStatus.Dispatched, clock, at =>
        {
            (Lines, DispatchedAt, DispatchedBy) = ([.. taken.Select(TransferLine.Sent)], at, actor);
            return new TransferDispatched(Id.Value, Number.ToString(), Lines, actor) { OccurredAt = at };
        });

    /// <summary>The lines as they are put away, each once, in the bin named for it; or why that is not the whole transfer.</summary>
    public Result<IReadOnlyList<TransferLine>> Arriving(IReadOnlyList<ArrivedLineInput> arrived)
    {
        ArgumentNullException.ThrowIfNull(arrived);
        if (Status != TransferStatus.Dispatched)
        {
            return NotOnRoad;
        }

        var inOrder = arrived.OrderBy(line => line.Line).ToList();
        return inOrder.Select(line => line.Line).SequenceEqual(Enumerable.Range(0, Lines.Count))
            ? Result.Success<IReadOnlyList<TransferLine>>([.. Lines.Zip(inOrder, (line, put) => line with { BinId = put.BinId })])
            : ReceiptLinesInvalid;
    }

    /// <summary>It is there, whole; the posting is the caller's.</summary>
    public Result<bool> Receive(TimeProvider clock, IReadOnlyList<TransferLine> arrived, string? actor) =>
        StepTo(TransferStatus.Received, clock, at =>
        {
            (ReceivedAt, ReceivedBy) = (at, actor);
            return new TransferReceived(Id.Value, Number.ToString(), arrived, actor) { OccurredAt = at };
        });

    /// <summary>Only what is on the road is received; only what is prepared leaves or is cancelled.</summary>
    private Result<bool> StepTo(TransferStatus next, TimeProvider clock, Func<DateTimeOffset, DomainEvent> record)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var (from, refusal) = next == TransferStatus.Received ? (TransferStatus.Dispatched, NotOnRoad) : (TransferStatus.Prepared, NotPrepared);
        if (Status != from)
        {
            return refusal;
        }

        Status = next;
        Raise(record(clock.GetUtcNow()));
        return true;
    }
}

/// <summary>A line that arrived: its place in the transfer, the first being 0, and the bin it is put in.</summary>
public sealed record ArrivedLineInput
{
    public int Line { get; init; }

    /// <summary>The store has bins or it has none.</summary>
    public Guid? BinId { get; init; }
}

/// <summary>
/// Goods of a transfer that got on the road (above zero) or off it (below): the other side of an entry of a store's
/// ledger, so that nothing appears or disappears between the two (ADR-0060 §1). Never changed. Tenant-owned (RLS).
/// </summary>
public sealed class TransitEntry : ITenantOwned
{
    private TransitEntry()
    {
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public StockTransferId TransferId { get; private set; }

    /// <summary>The place of the line in the transfer, the first being 0.</summary>
    public int Line { get; private set; }

    public StockItemId ItemId { get; private set; }

    public decimal Quantity { get; private set; }

    public string Unit { get; private set; } = null!;

    public decimal Value { get; private set; }

    public string Currency { get; private set; } = null!;

    public string? Lot { get; private set; }

    public string? Serial { get; private set; }

    public DateTimeOffset PostedAt { get; private set; }

    /// <summary>What left a store is on the road, and what entered one no longer is.</summary>
    public static TransitEntry Against(TimeProvider clock, StockTransfer transfer, int line, StockEntry entry)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(transfer);
        ArgumentNullException.ThrowIfNull(entry);
        return new()
        {
            Id = Guid.CreateVersion7(clock.GetUtcNow()),
            TenantId = transfer.TenantId,
            TransferId = transfer.Id,
            Line = line,
            ItemId = entry.ItemId,
            Quantity = -entry.Quantity,
            Unit = entry.Unit,
            Value = -entry.Value,
            Currency = entry.Currency,
            Lot = entry.Lot,
            Serial = entry.Serial,
            PostedAt = entry.PostedAt,
        };
    }
}
