using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Domain;

public readonly record struct WornPartsId(Guid Value) : IEntityId<WornPartsId>
{
    public static WornPartsId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>A worn part as a person gives it: what came off the machine, and what is to become of it.</summary>
public sealed record WornLineInput
{
    public Guid ItemId { get; init; }

    /// <summary>In the item's base unit.</summary>
    public decimal Quantity { get; init; }

    /// <summary><c>refurbish</c> or <c>scrap</c>.</summary>
    public string? Condition { get; init; }

    /// <summary>For an item followed by lot.</summary>
    public string? Lot { get; init; }

    /// <summary>For an item followed by serial number: the numbers of the pieces taken off, one per piece.</summary>
    public IReadOnlyList<string>? Serials { get; init; }

    /// <summary>The bin it is put in; the store has bins or it has none.</summary>
    public Guid? BinId { get; init; }

    /// <summary>The same line as goods received for nothing: worn parts are counted by the rules of a receipt.</summary>
    public ReceiptLineInput AsReceived() => new() { ItemId = ItemId, Quantity = Quantity, UnitPrice = 0, Lot = Lot, Serials = Serials, BinId = BinId };
}

/// <summary>What is to become of a worn part.</summary>
public static class WornConditions
{
    public static bool IsKnown(string? condition) => condition is "refurbish" or "scrap";
}

/// <summary>A worn part as it was taken in: worth nothing (ADR-0058 §7).</summary>
public sealed record WornLine : IStockLine
{
    public required Guid ItemId { get; init; }

    public required string ItemCode { get; init; }

    public required decimal Quantity { get; init; }

    public required string Unit { get; init; }

    public required string Condition { get; init; }

    public string? Lot { get; init; }

    public IReadOnlyList<string> Serials { get; init; } = [];

    public Guid? BinId { get; init; }

    decimal IStockLine.Value => 0;

    public static WornLine Of(ReceiptLine counted, string condition)
    {
        ArgumentNullException.ThrowIfNull(counted);
        return new()
        {
            ItemId = counted.ItemId,
            ItemCode = counted.ItemCode,
            Quantity = counted.Quantity,
            Unit = counted.Unit,
            Condition = condition,
            Lot = counted.Lot,
            Serials = counted.Serials,
            BinId = counted.BinId,
        };
    }
}

/// <summary>What worn parts came off: a machine, through a work order or not.</summary>
public sealed record WornOrigin(Guid? WorkOrderId, Guid AssetId, string? Note)
{
    public const int NoteMaxLength = 500;

    public static readonly Error Invalid = Error.Validation(
        "inventory.worn_origin_invalid", "Name the work order or the machine of the company the parts came off, and a note of at most 500 characters.");
}

/// <summary>What was taken in: where it came off, the store's currency, and the parts.</summary>
public sealed record WornContent(WornOrigin Origin, string Currency, IReadOnlyList<WornLine> Lines);

[EventType("inventory.worn_parts_taken.v1")]
[AuditSubject("worn_parts", nameof(WornPartsId))]
public sealed record WornPartsTaken(Guid WornPartsId, Guid WarehouseId, WornContent Content, string? Actor) : DomainEvent;

/// <summary>
/// Worn parts taken off a machine and kept in a quarantine store (US-P5-INV-06 AC1): posted once, never changed. They are
/// not the parts that were issued, so no issue and no cost of a work order changes. Tenant-owned (RLS).
/// </summary>
public sealed class WornParts : AggregateRoot<WornPartsId>, ITenantOwned
{
    private WornParts(WornPartsId id)
        : base(id)
    {
    }

    // EF Core
    private WornParts()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    public Guid? WorkOrderId { get; private set; }

    public Guid AssetId { get; private set; }

    public string? Note { get; private set; }

    public string Currency { get; private set; } = null!;

    public IReadOnlyList<WornLine> Lines { get; private set; } = [];

    public DateTimeOffset TakenAt { get; private set; }

    public string? TakenBy { get; private set; }

    public static WornParts Post(TimeProvider clock, Warehouse store, WornContent content, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(content);
        var at = clock.GetUtcNow();
        var worn = new WornParts(EntityId.New<WornPartsId>(clock))
        {
            TenantId = store.TenantId,
            WarehouseId = store.Id,
            WorkOrderId = content.Origin.WorkOrderId,
            AssetId = content.Origin.AssetId,
            Note = content.Origin.Note,
            Currency = content.Currency,
            Lines = content.Lines,
            TakenAt = at,
            TakenBy = actor,
        };
        worn.Raise(new WornPartsTaken(worn.Id.Value, store.Id.Value, content, actor) { OccurredAt = at });
        return worn;
    }
}
