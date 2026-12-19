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
}

/// <summary>A line as it was issued: what was counted, and what it was worth in the store at that moment (ADR-0058 §1).</summary>
public sealed record IssueLine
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

    public static readonly Error Tracked = Error.Validation(
        "inventory.issue_item_tracked", "An item followed by lot or serial number cannot be issued here yet.");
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

    public decimal Total => Lines.Sum(line => line.Value);

    public static StockIssue Post(TimeProvider clock, Warehouse store, IssueContent content, string? actor)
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
            IssuedBy = actor,
        };
        issue.Raise(new StockIssued(issue.Id.Value, store.Id.Value, content, actor) { OccurredAt = at });
        return issue;
    }
}
