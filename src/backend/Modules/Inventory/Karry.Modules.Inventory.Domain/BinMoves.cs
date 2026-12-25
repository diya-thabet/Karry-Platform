using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Domain;

public readonly record struct BinMoveId(Guid Value) : IEntityId<BinMoveId>
{
    public static BinMoveId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>What is moved, as a person gives it: how many of an item, from where to which bin.</summary>
public sealed record BinMoveLineInput
{
    public Guid ItemId { get; init; }

    /// <summary>In the item's base unit; for an item followed by serial number, how many are named.</summary>
    public decimal Quantity { get; init; }

    /// <summary>The bin it is in; null for stock that was never placed (it came before the store had bins).</summary>
    public Guid? FromBinId { get; init; }

    public Guid? ToBinId { get; init; }

    /// <summary>For an item followed by lot.</summary>
    public string? Lot { get; init; }

    /// <summary>For an item followed by serial number: the pieces, one number each.</summary>
    public IReadOnlyList<string>? Serials { get; init; }
}

/// <summary>A line as it was moved, with the codes the bins had.</summary>
public sealed record BinMoveLine : IStockLine
{
    public required Guid ItemId { get; init; }

    public required string ItemCode { get; init; }

    public required decimal Quantity { get; init; }

    public required string Unit { get; init; }

    public string? Lot { get; init; }

    public IReadOnlyList<string> Serials { get; init; } = [];

    /// <summary>Null when it was not in a bin yet.</summary>
    public Guid? FromBinId { get; init; }

    public string? FromBin { get; init; }

    public required Guid ToBinId { get; init; }

    public required string ToBin { get; init; }

    // A bin only places stock: it carries no value (ADR-0057 §13).
    decimal IStockLine.Value => 0;

    Guid? IStockLine.BinId => ToBinId;
}

[EventType("inventory.bin_move_posted.v1")]
[AuditSubject("bin_move", nameof(BinMoveId))]
public sealed record BinMovePosted(Guid BinMoveId, Guid WarehouseId, IReadOnlyList<BinMoveLine> Lines, string? Actor) : DomainEvent;

/// <summary>
/// Stock put in another bin of the same store, or in a bin for the first time (ADR-0060 §14): posted once, never changed.
/// It writes no ledger entry: a store holds as much as before, of the same lots and at the same value, and entries say
/// only what a store holds. Tenant-owned (RLS).
/// </summary>
public sealed class BinMove : AggregateRoot<BinMoveId>, ITenantOwned
{
    public static readonly Error LinesInvalid = Error.Validation("inventory.bin_move_lines_invalid", "Give 1 to 100 lines, each to another bin than the one the stock is in.");

    public static readonly Error UnplacedShort = Error.Conflict("inventory.stock_short_unplaced", "The store has less of this item without a bin than is asked for.");

    private BinMove(BinMoveId id)
        : base(id)
    {
    }

    // EF Core
    private BinMove()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    public IReadOnlyList<BinMoveLine> Lines { get; private set; } = [];

    public DateTimeOffset MovedAt { get; private set; }

    public string? MovedBy { get; private set; }

    public static BinMove Post(TimeProvider clock, Warehouse store, IReadOnlyList<BinMoveLine> lines, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(store);
        var at = clock.GetUtcNow();
        var move = new BinMove(EntityId.New<BinMoveId>(clock)) { TenantId = store.TenantId, WarehouseId = store.Id, Lines = lines, MovedAt = at, MovedBy = actor };
        move.Raise(new BinMovePosted(move.Id.Value, store.Id.Value, lines, actor) { OccurredAt = at });
        return move;
    }
}
