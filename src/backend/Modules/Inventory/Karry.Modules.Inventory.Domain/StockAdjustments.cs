using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Domain;

public readonly record struct StockAdjustmentId(Guid Value) : IEntityId<StockAdjustmentId>
{
    public static StockAdjustmentId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

public enum AdjustmentStatus
{
    Submitted = 1,
    Approved = 2,
    Rejected = 3,
}

/// <summary>A correction as a person gives it: how much more (above zero) or less (below zero) there is than the store says.</summary>
public sealed record AdjustmentLineInput
{
    public Guid ItemId { get; init; }

    /// <summary>In the item's base unit; below zero for stock that is missing or thrown away.</summary>
    public decimal Quantity { get; init; }

    /// <summary>Only for stock found of an item the store holds none of; otherwise it is worth the store's average.</summary>
    public decimal? UnitCost { get; init; }

    /// <summary>For an item followed by lot.</summary>
    public string? Lot { get; init; }

    /// <summary>For an item followed by serial number: the pieces, one number each.</summary>
    public IReadOnlyList<string>? Serials { get; init; }

    /// <summary>The bin it is put in or taken from; the store has bins or it has none.</summary>
    public Guid? BinId { get; init; }
}

/// <summary>A correction as it was counted: how much, which way, and what it is worth.</summary>
public sealed record AdjustmentLine : IStockLine
{
    public required Guid ItemId { get; init; }

    public required string ItemCode { get; init; }

    public required AdjustmentLineInput Entered { get; init; }

    /// <summary>What the store said it held of the item before, for the person who approves.</summary>
    public required decimal Held { get; init; }

    /// <summary>Always above zero; <see cref="Adds"/> says which way.</summary>
    public required decimal Quantity { get; init; }

    public required string Unit { get; init; }

    public required decimal Value { get; init; }

    public string? Lot { get; init; }

    public IReadOnlyList<string> Serials { get; init; } = [];

    public Guid? BinId { get; init; }

    public bool Adds => Entered.Quantity > 0;

    public int Sign => Adds ? 1 : -1;

    public static AdjustmentLine Of(AdjustmentLineInput entered, IStockLine counted, (string ItemCode, decimal Held, decimal Value) figures)
    {
        ArgumentNullException.ThrowIfNull(entered);
        ArgumentNullException.ThrowIfNull(counted);
        return new()
        {
            ItemId = counted.ItemId,
            ItemCode = figures.ItemCode,
            Entered = entered,
            Held = figures.Held,
            Quantity = counted.Quantity,
            Unit = counted.Unit,
            Value = figures.Value,
            Lot = counted.Lot,
            Serials = counted.Serials,
            BinId = counted.BinId,
        };
    }

    /// <summary>Whether counting it again gives what was submitted; what else the store holds may have moved.</summary>
    public bool Posts(AdjustmentLine submitted)
    {
        ArgumentNullException.ThrowIfNull(submitted);
        return (ItemId, Sign, Quantity, Unit, Value, Lot, BinId) == (submitted.ItemId, submitted.Sign, submitted.Quantity, submitted.Unit, submitted.Value, submitted.Lot, submitted.BinId)
            && Serials.SequenceEqual(submitted.Serials);
    }
}

/// <summary>What an adjustment says: why, and what changes.</summary>
public sealed record AdjustmentContent(string Reason, string Currency, IReadOnlyList<AdjustmentLine> Lines);

[EventType("inventory.adjustment_submitted.v1")]
[AuditSubject("stock_adjustment", nameof(AdjustmentId))]
public sealed record AdjustmentSubmitted(Guid AdjustmentId, Guid WarehouseId, AdjustmentContent Content, string? Actor) : DomainEvent;

[EventType("inventory.adjustment_approved.v1")]
[AuditSubject("stock_adjustment", nameof(AdjustmentId))]
public sealed record AdjustmentApproved(Guid AdjustmentId, Guid WarehouseId, AdjustmentContent Content, string? Actor) : DomainEvent;

[EventType("inventory.adjustment_rejected.v1")]
[AuditSubject("stock_adjustment", nameof(AdjustmentId))]
public sealed record AdjustmentRejected(Guid AdjustmentId, Guid WarehouseId, string Reason, string? Actor) : DomainEvent;

/// <summary>
/// A correction of what a store holds (US-P5-INV-07, ADR-0058 §8): submitted with a reason by one person, and posted to
/// the ledger only when another approves it. Tenant-owned (RLS).
/// </summary>
public sealed class StockAdjustment : AggregateRoot<StockAdjustmentId>, ITenantOwned
{
    public const int ReasonMaxLength = 500;

    public static readonly Error NotFound = Error.NotFound("inventory.adjustment_not_found", "No such adjustment in this store.");

    public static readonly Error NotPending = Error.Conflict("inventory.adjustment_not_pending", "This adjustment has already been decided.");

    public static readonly Error SamePerson = Error.Forbidden("inventory.adjustment_same_person", "An adjustment is approved by someone other than the person who submitted it.");

    public static readonly Error ReasonInvalid = Error.Validation("inventory.adjustment_reason_invalid", "Give the reason, in at most 500 characters.");

    public static readonly Error Changed = Error.Conflict(
        "inventory.adjustment_changed", "The stock moved since this adjustment was submitted, and it would not post what was submitted: reject it and submit it again.");

    public static readonly Error CostInvalid = Error.Validation(
        "inventory.adjustment_cost_invalid", "Give a unit cost for an item the store holds none of; for an item it holds give none, what is found is worth the store's average.");

    public static readonly Error Forbidden = Error.Forbidden("inventory.adjustment_forbidden", "You do not adjust the stock of this store, or do not approve its adjustments.");

    private StockAdjustment(StockAdjustmentId id)
        : base(id)
    {
    }

    // EF Core
    private StockAdjustment()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    /// <summary>Why the stock is corrected.</summary>
    public string Reason { get; private set; } = null!;

    public string Currency { get; private set; } = null!;

    public IReadOnlyList<AdjustmentLine> Lines { get; private set; } = [];

    public AdjustmentStatus Status { get; private set; }

    public DateTimeOffset SubmittedAt { get; private set; }

    public string? SubmittedBy { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    public string? DecidedBy { get; private set; }

    /// <summary>Why it was rejected.</summary>
    public string? RejectedFor { get; private set; }

    /// <summary>What it adds to the value of the store, or below zero takes from it.</summary>
    public decimal Total => Lines.Sum(line => line.Sign * line.Value);

    /// <summary>A reason as it is kept, or why it is none.</summary>
    public static Result<string> ReasonOf(string? reason) =>
        reason?.Trim() is { Length: > 0 and <= ReasonMaxLength } why ? why : ReasonInvalid;

    public static StockAdjustment Submit(TimeProvider clock, Warehouse store, AdjustmentContent content, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(content);
        var at = clock.GetUtcNow();
        var adjustment = new StockAdjustment(EntityId.New<StockAdjustmentId>(clock))
        {
            TenantId = store.TenantId,
            WarehouseId = store.Id,
            Reason = content.Reason,
            Currency = content.Currency,
            Lines = content.Lines,
            Status = AdjustmentStatus.Submitted,
            SubmittedAt = at,
            SubmittedBy = actor,
        };
        adjustment.Raise(new AdjustmentSubmitted(adjustment.Id.Value, store.Id.Value, content, actor) { OccurredAt = at });
        return adjustment;
    }

    /// <summary>Someone other than the submitter agrees; the posting it allows is the caller's.</summary>
    public Result<bool> Approve(TimeProvider clock, string? actor)
    {
        var decided = Decide(clock, AdjustmentStatus.Approved, actor);
        if (decided.IsSuccess)
        {
            Raise(new AdjustmentApproved(Id.Value, WarehouseId.Value, new AdjustmentContent(Reason, Currency, Lines), actor) { OccurredAt = decided.Value });
        }

        return decided.IsSuccess ? true : decided.Error;
    }

    public Result<bool> Reject(TimeProvider clock, string? reason, string? actor)
    {
        var why = ReasonOf(reason);
        if (!why.IsSuccess)
        {
            return why.Error;
        }

        var decided = Decide(clock, AdjustmentStatus.Rejected, actor);
        if (!decided.IsSuccess)
        {
            return decided.Error;
        }

        RejectedFor = why.Value;
        Raise(new AdjustmentRejected(Id.Value, WarehouseId.Value, why.Value, actor) { OccurredAt = decided.Value });
        return true;
    }

    /// <summary>Whether <paramref name="actor"/> may still decide it: it is waiting, and they are not who submitted it.</summary>
    public Result<bool> DecidableBy(string? actor)
    {
        if (Status != AdjustmentStatus.Submitted)
        {
            return NotPending;
        }

        return FourEyes.MayDecide(actor, SubmittedBy) ? true : SamePerson;
    }

    private Result<DateTimeOffset> Decide(TimeProvider clock, AdjustmentStatus status, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var decidable = DecidableBy(actor);
        if (!decidable.IsSuccess)
        {
            return decidable.Error;
        }

        var at = clock.GetUtcNow();
        (Status, DecidedAt, DecidedBy) = (status, at, actor);
        return at;
    }
}
