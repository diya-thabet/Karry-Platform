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

    /// <summary>It arrived with something missing, damaged or extra that is not settled yet; what is missing or damaged is still on the road.</summary>
    Disputed = 5,
}

/// <summary>The number of a transfer, on its waybill: <c>TR-2026-0001</c>.</summary>
public readonly record struct TransferNumber(int Year, int Sequence)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"TR-{Year}-{Sequence:0000}");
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
public sealed record TransferReceived(Guid TransferId, string Number, TransferArrival Arrival, string? Actor) : DomainEvent;

[EventType("inventory.transfer_settled.v1")]
[AuditSubject("stock_transfer", nameof(TransferId))]
public sealed record TransferSettled(Guid TransferId, string Number, SettledDifference Difference, string? Actor) : DomainEvent;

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

    public static readonly Error ReceiptLinesInvalid = Error.Validation("inventory.transfer_receipt_lines_invalid", "Give every line of the transfer once; what is good, damaged and missing add up to what was sent, and pieces with a serial number are named.");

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

    /// <summary>What was found when it arrived; null before that.</summary>
    public TransferArrival? Arrival { get; private set; }

    /// <summary>How the differences were settled, one after the other.</summary>
    public IReadOnlyList<SettledDifference> Settlements { get; private set; } = [];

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

    /// <summary>What of it arrived in good order, each line in the bin named for it; or why what is given does not add up to what was sent.</summary>
    public Result<(TransferArrival Arrival, IReadOnlyList<PlacedLine> Good)> Arriving(IReadOnlyList<ArrivedLineInput> arrived, IReadOnlyList<ExtraGoods> extra)
    {
        ArgumentNullException.ThrowIfNull(arrived);
        ArgumentNullException.ThrowIfNull(extra);
        if (Status != TransferStatus.Dispatched)
        {
            return NotOnRoad;
        }

        var inOrder = arrived.OrderBy(line => line.Line).ToList();
        if (!inOrder.Select(line => line.Line).SequenceEqual(Enumerable.Range(0, Lines.Count)) || !Lines.Zip(inOrder).All(pair => ArrivalRules.AddsUp(pair.First, pair.Second)))
        {
            return ReceiptLinesInvalid;
        }

        var good = Lines.Zip(inOrder, (sent, found) => new PlacedLine(found.Line, ArrivalRules.Good(sent, found))).Where(placed => placed.Line.Quantity > 0).ToList();
        return (new TransferArrival { Lines = [.. inOrder.Select(ArrivalRules.Tidy)], Extra = extra }, good);
    }

    /// <summary>It is there, whole or not; the posting is the caller's.</summary>
    public Result<bool> Receive(TimeProvider clock, TransferArrival arrival, string? actor)
    {
        ArgumentNullException.ThrowIfNull(arrival);
        return StepTo(arrival.Differs ? TransferStatus.Disputed : TransferStatus.Received, clock, at =>
        {
            (Arrival, ReceivedAt, ReceivedBy) = (arrival, at, actor);
            return new TransferReceived(Id.Value, Number.ToString(), arrival, actor) { OccurredAt = at };
        });
    }

    /// <summary>What of a line is still missing or damaged and not settled, with its share of the value.</summary>
    public TransferLine? Open(int line)
    {
        if (Status != TransferStatus.Disputed || Arrival?.Lines.ElementAtOrDefault(line) is not { } found)
        {
            return null;
        }

        var settled = Settlements.Where(one => one.Line == line).ToList();
        var sent = Lines[line];
        var good = ArrivalRules.Good(sent, found);
        return sent with
        {
            Quantity = found.Missing + found.Damaged - settled.Sum(one => one.Quantity),
            Value = sent.Value - good.Value - settled.Sum(one => one.Value),
            Serials = [.. sent.Serials.Except(good.Serials, StringComparer.Ordinal).Except(settled.SelectMany(one => one.Serials), StringComparer.Ordinal)],
            BinId = null,
        };
    }

    /// <summary>The goods a settlement is about, or why it cannot be: more than is open, or by someone who signed for the goods.</summary>
    public Result<SettledDifference> Settling(TransferSettlementInput input, string? actor)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (Status != TransferStatus.Disputed)
        {
            return DifferenceRules.NotOpen;
        }

        if (!FourEyes.MayDecide(actor, DispatchedBy) || !FourEyes.MayDecide(actor, ReceivedBy))
        {
            return DifferenceRules.SamePerson;
        }

        return DifferenceRules.Settle(this, input);
    }

    /// <summary>The goods of a settled difference, as they leave the road; none for the extra goods, which never were on it.</summary>
    public PlacedLine? GoodsOf(SettledDifference settled)
    {
        ArgumentNullException.ThrowIfNull(settled);
        return settled.Line is { } at
            ? new PlacedLine(at, Lines[at] with { Quantity = settled.Quantity, Value = settled.Value, Serials = settled.Serials, BinId = settled.BinId })
            : null;
    }

    /// <summary>One difference is settled; once none is left the transfer is received. The posting is the caller's.</summary>
    public void Settle(TimeProvider clock, SettledDifference settled, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(settled);
        var at = clock.GetUtcNow();
        var kept = settled with { SettledAt = at, SettledBy = actor };
        Settlements = [.. Settlements, kept];
        Raise(new TransferSettled(Id.Value, Number.ToString(), kept, actor) { OccurredAt = at });
        var extraOpen = Arrival!.Extra.Count > 0 && Settlements.All(one => one.Line is not null);
        if (!extraOpen && Enumerable.Range(0, Lines.Count).All(line => Open(line) is not { Quantity: > 0 }))
        {
            Status = TransferStatus.Received;
        }
    }

    /// <summary>Only what is on the road is received; only what is prepared leaves or is cancelled.</summary>
    private Result<bool> StepTo(TransferStatus next, TimeProvider clock, Func<DateTimeOffset, DomainEvent> record)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var (from, refusal) = next is TransferStatus.Received or TransferStatus.Disputed ? (TransferStatus.Dispatched, NotOnRoad) : (TransferStatus.Prepared, NotPrepared);
        if (Status != from)
        {
            return refusal;
        }

        Status = next;
        Raise(record(clock.GetUtcNow()));
        return true;
    }
}
