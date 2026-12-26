using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Domain;

public readonly record struct StockItemId(Guid Value) : IEntityId<StockItemId>
{
    public static StockItemId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

[EventType("inventory.item_created.v1")]
[AuditSubject("stock_item", nameof(StockItemId))]
public sealed record StockItemCreated(Guid StockItemId, ItemSheet Sheet, string? Actor) : DomainEvent;

[EventType("inventory.item_changed.v1")]
[AuditSubject("stock_item", nameof(StockItemId))]
public sealed record StockItemChanged(Guid StockItemId, ItemSheet Before, ItemSheet After, string? Actor) : DomainEvent;

[EventType("inventory.item_archived.v1")]
[AuditSubject("stock_item", nameof(StockItemId))]
public sealed record StockItemArchived(Guid StockItemId, string Code, string? Actor) : DomainEvent;

[EventType("inventory.item_restored.v1")]
[AuditSubject("stock_item", nameof(StockItemId))]
public sealed record StockItemRestored(Guid StockItemId, string Code, string? Actor) : DomainEvent;

/// <summary>
/// Something the company keeps in its stores (US-P5-INV-02), the same for every site. Tenant-owned (RLS), archived,
/// never deleted: its code stays taken.
/// </summary>
public sealed class StockItem : AggregateRoot<StockItemId>, ITenantOwned
{
    public static readonly Error Archived = Error.Conflict("inventory.item_archived", "An archived item keeps its details; restore it first.");

    public static readonly Error Stocked = Error.Conflict("inventory.item_stocked", "An item that has had stock keeps its unit and tracking.");

    public static readonly Error PacksStocked = Error.Conflict("inventory.item_packs_stocked", "An item that has had stock keeps the packs it has, with their sizes. Add a new pack instead.");

    private StockItem(StockItemId id, TenantId tenantId, DateTimeOffset at)
        : base(id)
    {
        TenantId = tenantId;
        CreatedAt = at;
        ChangedAt = at;
    }

    // EF Core
    private StockItem()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    /// <summary>Unique in the company.</summary>
    public string Code { get; private set; } = null!;

    public ItemSheet Sheet { get; private set; } = null!;

    public bool IsArchived { get; private set; }

    /// <summary>When it first had stock; its unit, its tracking and the packs it has are fixed from then on (ADR-0057 §7).</summary>
    public DateTimeOffset? StockedSince { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    /// <summary>The record version (PostgreSQL <c>xmin</c>): a form sends it back as <c>If-Match</c>.</summary>
    public uint Version { get; private set; }

    public static StockItem Create(TimeProvider clock, TenantId tenant, ItemSheet sheet, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(sheet);
        var at = clock.GetUtcNow();
        var item = new StockItem(EntityId.New<StockItemId>(clock), tenant, at) { Code = sheet.Code, Sheet = sheet };
        item.Raise(new StockItemCreated(item.Id.Value, sheet, actor) { OccurredAt = at });
        return item;
    }

    /// <summary>A new sheet; false when it says what the item already says (no ledger entry).</summary>
    public Result<bool> Change(TimeProvider clock, ItemSheet sheet, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(sheet);
        if (IsArchived)
        {
            return Archived;
        }

        var before = Sheet;
        if (sheet.SaysTheSameAs(before))
        {
            return false;
        }

        if (StockedSince is not null && (sheet.Unit, sheet.Tracking) != (before.Unit, before.Tracking))
        {
            return Stocked;
        }

        if (StockedSince is not null && !sheet.KeepsPacksOf(before))
        {
            return PacksStocked;
        }

        Code = sheet.Code;
        Sheet = sheet;
        ChangedAt = clock.GetUtcNow();
        Raise(new StockItemChanged(Id.Value, before, sheet, actor) { OccurredAt = ChangedAt });
        return true;
    }

    /// <summary>Remembers that the item has had stock.</summary>
    public void MarkStocked(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        StockedSince ??= clock.GetUtcNow();
    }

    /// <summary>Takes the item out of the list; false when it already is.</summary>
    public bool Archive(TimeProvider clock, string? actor) =>
        MoveTo(clock, archived: true, at => new StockItemArchived(Id.Value, Code, actor) { OccurredAt = at });

    /// <summary>Brings an archived item back; false when it is not archived.</summary>
    public bool Restore(TimeProvider clock, string? actor) =>
        MoveTo(clock, archived: false, at => new StockItemRestored(Id.Value, Code, actor) { OccurredAt = at });

    private bool MoveTo(TimeProvider clock, bool archived, Func<DateTimeOffset, DomainEvent> happened)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (IsArchived == archived)
        {
            return false;
        }

        IsArchived = archived;
        ChangedAt = clock.GetUtcNow();
        Raise(happened(ChangedAt));
        return true;
    }
}
