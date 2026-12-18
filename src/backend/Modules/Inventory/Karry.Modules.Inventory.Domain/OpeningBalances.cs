using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Domain;

public readonly record struct OpeningBalanceId(Guid Value) : IEntityId<OpeningBalanceId>
{
    public static OpeningBalanceId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

public enum OpeningStatus
{
    Submitted = 1,
    Approved = 2,
    Rejected = 3,
}

[EventType("inventory.opening_submitted.v1")]
[AuditSubject("opening_balance", nameof(OpeningId))]
public sealed record OpeningSubmitted(Guid OpeningId, Guid WarehouseId, int Lines, string? Actor) : DomainEvent;

[EventType("inventory.opening_approved.v1")]
[AuditSubject("opening_balance", nameof(OpeningId))]
public sealed record OpeningApproved(Guid OpeningId, Guid WarehouseId, Guid ReceiptId, string? Actor) : DomainEvent;

[EventType("inventory.opening_rejected.v1")]
[AuditSubject("opening_balance", nameof(OpeningId))]
public sealed record OpeningRejected(Guid OpeningId, Guid WarehouseId, string Reason, string? Actor) : DomainEvent;

/// <summary>
/// What a store held on the day the company started with Karry (US-P5-INV-03, ADR-0057 §12): submitted by one person,
/// and posted to the ledger only when another approves it. Tenant-owned (RLS).
/// </summary>
public sealed class OpeningBalance : AggregateRoot<OpeningBalanceId>, ITenantOwned
{
    public const int ReasonMaxLength = 500;

    public static readonly Error NotFound = Error.NotFound("inventory.opening_not_found", "No such opening balance in this store.");

    public static readonly Error Pending = Error.Conflict("inventory.opening_pending", "This store already has an opening balance waiting to be approved.");

    public static readonly Error NotPending = Error.Conflict("inventory.opening_not_pending", "This opening balance has already been decided.");

    public static readonly Error SamePerson = Error.Forbidden("inventory.opening_same_person", "An opening balance is approved by someone other than the person who submitted it.");

    public static readonly Error StoreHasStock = Error.Conflict("inventory.opening_store_has_stock", "An item of this opening balance already has stock in the store: correct it with an adjustment.");

    public static readonly Error ReasonInvalid = Error.Validation("inventory.opening_reason_invalid", "Give the reason, in at most 500 characters.");

    public static readonly Error Changed = Error.Conflict(
        "inventory.opening_changed", "An item of this opening balance changed since it was submitted: submit it again.");

    public static readonly Error Forbidden = Error.Forbidden("inventory.opening_forbidden", "You do not approve opening balances of this store.");

    private OpeningBalance(OpeningBalanceId id)
        : base(id)
    {
    }

    // EF Core
    private OpeningBalance()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    /// <summary>The currency the lines were valued in when submitted.</summary>
    public string Currency { get; private set; } = null!;

    public IReadOnlyList<ReceiptLine> Lines { get; private set; } = [];

    public OpeningStatus Status { get; private set; }

    public DateTimeOffset SubmittedAt { get; private set; }

    public string? SubmittedBy { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    public string? DecidedBy { get; private set; }

    /// <summary>Why it was rejected.</summary>
    public string? Reason { get; private set; }

    /// <summary>The receipt an approval posted.</summary>
    public GoodsReceiptId? ReceiptId { get; private set; }

    public decimal Total => Lines.Sum(line => line.Value);

    public static OpeningBalance Submit(TimeProvider clock, Warehouse store, (string Currency, IReadOnlyList<ReceiptLine> Lines) counted, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(store);
        var at = clock.GetUtcNow();
        var opening = new OpeningBalance(EntityId.New<OpeningBalanceId>(clock))
        {
            TenantId = store.TenantId,
            WarehouseId = store.Id,
            Currency = counted.Currency,
            Lines = counted.Lines,
            Status = OpeningStatus.Submitted,
            SubmittedAt = at,
            SubmittedBy = actor,
        };
        opening.Raise(new OpeningSubmitted(opening.Id.Value, store.Id.Value, counted.Lines.Count, actor) { OccurredAt = at });
        return opening;
    }

    /// <summary>Someone other than the submitter agrees; the posting it allows is the caller's.</summary>
    public Result<bool> Approve(TimeProvider clock, GoodsReceiptId receipt, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var decided = DecidableBy(actor);
        if (!decided.IsSuccess)
        {
            return decided;
        }

        var at = clock.GetUtcNow();
        (Status, DecidedAt, DecidedBy, ReceiptId) = (OpeningStatus.Approved, at, actor, receipt);
        Raise(new OpeningApproved(Id.Value, WarehouseId.Value, receipt.Value, actor) { OccurredAt = at });
        return true;
    }

    public Result<bool> Reject(TimeProvider clock, string? reason, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var why = (reason ?? string.Empty).Trim();
        if (why.Length is 0 or > ReasonMaxLength)
        {
            return ReasonInvalid;
        }

        var decided = DecidableBy(actor);
        if (!decided.IsSuccess)
        {
            return decided;
        }

        var at = clock.GetUtcNow();
        (Status, DecidedAt, DecidedBy, Reason) = (OpeningStatus.Rejected, at, actor, why);
        Raise(new OpeningRejected(Id.Value, WarehouseId.Value, why, actor) { OccurredAt = at });
        return true;
    }

    /// <summary>Whether <paramref name="actor"/> may still decide it: it is waiting, and they are not who submitted it.</summary>
    public Result<bool> DecidableBy(string? actor)
    {
        if (Status != OpeningStatus.Submitted)
        {
            return NotPending;
        }

        // Whatever the role, the person who submitted does not decide; someone unknown does not either, nor when nobody is known to have submitted it.
        return actor is null || SubmittedBy is null || actor == SubmittedBy ? SamePerson : true;
    }
}
