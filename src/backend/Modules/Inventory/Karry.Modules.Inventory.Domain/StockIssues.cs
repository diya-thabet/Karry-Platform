using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Domain;

public readonly record struct StockIssueId(Guid Value) : IEntityId<StockIssueId>
{
    public static StockIssueId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>A line of an issue as a person gives it: how many, of the item or of one of its packs, from which bin.</summary>
public sealed record IssueLineInput
{
    public Guid ItemId { get; init; }

    public decimal Quantity { get; init; }

    /// <summary>One of the item's packs; null when the quantity is in the item's base unit.</summary>
    public string? Pack { get; init; }

    /// <summary>The bin it is taken from; the store has bins or it has none.</summary>
    public Guid? BinId { get; init; }

    /// <summary>For an item followed by lot: the lot it is taken from.</summary>
    public string? Lot { get; init; }

    /// <summary>For an item followed by serial number: the pieces, one number each; the quantity is how many.</summary>
    public IReadOnlyList<string>? Serials { get; init; }
}

/// <summary>A line as it was issued: what was counted, and what it was worth in the store at that moment (ADR-0058 §1).</summary>
public sealed record IssueLine : IStockLine
{
    public required Guid ItemId { get; init; }

    public required string ItemCode { get; init; }

    public required IssueLineInput Entered { get; init; }

    /// <summary>In the item's base unit.</summary>
    public required decimal Quantity { get; init; }

    public required string Unit { get; init; }

    /// <summary>What it cost out of the store: the average of the balance, and all that is left when the last unit goes.</summary>
    public required decimal Value { get; init; }

    public Guid? BinId { get; init; }

    public string? Lot { get; init; }

    public IReadOnlyList<string> Serials { get; init; } = [];
}

/// <summary>Where the parts go: a work order, or a machine directly (then with a reason).</summary>
public sealed record IssueTarget(Guid? WorkOrderId, Guid AssetId, string? Reason)
{
    public const int ReasonMaxLength = 500;

    public static readonly Error Invalid = Error.Validation(
        "inventory.issue_target_invalid", "Issue to a work order, or to a machine with a reason of at most 500 characters.");

    public static readonly Error WorkOrderUnusable = Error.NotFound(
        "inventory.issue_work_order_unusable", "Choose a work order of the company that is approved and not yet verified.");

    public static readonly Error AssetUnusable = Error.NotFound(
        "inventory.issue_asset_unusable", "Choose a machine of the company that is in service.");
}

/// <summary>The lot, or the pieces by serial number, a line takes.</summary>
public sealed record IssueBatch(string? Lot, IReadOnlyList<string> Serials);

/// <summary>What a lot or a serial number of an issue must be: of this store, and as the item is followed.</summary>
public static class IssueRules
{
    public static readonly Error BatchInvalid = Error.Validation(
        "inventory.issue_batch_invalid", "Name the lot for an item followed by lot, and each piece by its serial number for an item followed by serial number, each once, without a pack; for other items name neither.");

    public static readonly Error SerialMissing = Error.Conflict(
        "inventory.issue_serial_missing", "A serial number of this issue is not in stock in this store (or is in another bin).");

    /// <summary>The lot and serial numbers of a line, tidy, and checked against how the item is followed.</summary>
    public static Result<IssueBatch> BatchOf(ItemSheet item, IssueLineInput input)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(input);
        var lot = input.Lot is null ? null : Batch.Tidy(input.Lot);
        IReadOnlyList<string> serials = [.. (input.Serials ?? []).Select(Batch.Tidy)];
        var fits = item.Tracking switch
        {
            "lot" => Named(lot) && serials.Count == 0,
            "serial" => lot is null && string.IsNullOrWhiteSpace(input.Pack) && serials.Count == input.Quantity && serials.All(Named) && serials.Distinct(StringComparer.Ordinal).Count() == serials.Count,
            _ => lot is null && serials.Count == 0,
        };
        return fits ? new IssueBatch(lot, serials) : BatchInvalid;
    }

    /// <summary>Whether two lines of one issue name the same piece: it would leave twice.</summary>
    public static bool NamesAPieceTwice(IEnumerable<IssueLineInput> lines)
    {
        var seen = new HashSet<(Guid, string)>();
        return !lines.SelectMany(line => (line.Serials ?? []).Select(serial => (line.ItemId, Batch.Tidy(serial)))).All(seen.Add);
    }

    private static bool Named(string? number) => number is { Length: > 0 and <= Batch.MaxLength };
}

/// <summary>What an issue says, once its lines are costed.</summary>
public sealed record IssueContent(IssueTarget Target, string Currency, IReadOnlyList<IssueLine> Lines);

[EventType("inventory.stock_issued.v1")]
[AuditSubject("stock_issue", nameof(IssueId))]
public sealed record StockIssued(Guid IssueId, Guid WarehouseId, IssueContent Content, string? Actor) : DomainEvent;

/// <summary>Parts that left a store for a work order or a machine (US-P5-INV-05): posted once, never changed. Tenant-owned (RLS).</summary>
public sealed class StockIssue : AggregateRoot<StockIssueId>, ITenantOwned
{
    private StockIssue(StockIssueId id)
        : base(id)
    {
    }

    // EF Core
    private StockIssue()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    public Guid? WorkOrderId { get; private set; }

    public Guid AssetId { get; private set; }

    public string? Reason { get; private set; }

    public string Currency { get; private set; } = null!;

    public IReadOnlyList<IssueLine> Lines { get; private set; } = [];

    public DateTimeOffset IssuedAt { get; private set; }

    public string? IssuedBy { get; private set; }

    /// <summary>The issue signed on a tablet that this posts (ADR-0059 §6), at most once; null for one made in the portal.</summary>
    public SignedIssueId? SignedIssueId { get; private set; }

    public decimal Total => Lines.Sum(line => line.Value);

    public static StockIssue Post(TimeProvider clock, Warehouse store, IssueContent content, (string? Actor, SignedIssueId? Signed) by)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(content);
        var at = clock.GetUtcNow();
        var issue = new StockIssue(EntityId.New<StockIssueId>(clock))
        {
            TenantId = store.TenantId,
            WarehouseId = store.Id,
            WorkOrderId = content.Target.WorkOrderId,
            AssetId = content.Target.AssetId,
            Reason = content.Target.Reason,
            Currency = content.Currency,
            Lines = content.Lines,
            IssuedAt = at,
            IssuedBy = by.Actor,
            SignedIssueId = by.Signed,
        };
        issue.Raise(new StockIssued(issue.Id.Value, store.Id.Value, content, by.Actor) { OccurredAt = at });
        return issue;
    }
}
