using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Domain;

public readonly record struct BinId(Guid Value) : IEntityId<BinId>
{
    public static BinId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

public enum BinStatus
{
    Active = 1,
    Archived = 2,
}

[EventType("inventory.bin_added.v1")]
[AuditSubject("bin", nameof(BinId))]
public sealed record BinAdded(Guid BinId, Guid WarehouseId, string Code, string? Actor) : DomainEvent;

[EventType("inventory.bin_archived.v1")]
[AuditSubject("bin", nameof(BinId))]
public sealed record BinArchived(Guid BinId, Guid WarehouseId, string Code, string? Actor) : DomainEvent;

/// <summary>What a person gives for a bin.</summary>
public sealed record BinSheet(string? Code, string? Name);

/// <summary>A place in a store where stock is put (shelf, rack, yard), found by its code (ADR-0057 §13). Tenant-owned (RLS).</summary>
public sealed class Bin : AggregateRoot<BinId>, ITenantOwned
{
    public const int CodeMaxLength = 20;

    public const int NameMaxLength = 100;

    public static readonly Error CodeInvalid = Error.Validation("inventory.bin_code_invalid", "A bin code is letters, digits, - . or _, at most 20 characters.");

    public static readonly Error NameInvalid = Error.Validation("inventory.bin_name_invalid", "A bin name has at most 100 characters.");

    public static readonly Error CodeTaken = Error.Conflict("inventory.bin_code_taken", "Another bin of this store has this code.");

    public static readonly Error NotFound = Error.NotFound("inventory.bin_not_found", "No such bin in this store.");

    public static readonly Error HoldsStock = Error.Conflict("inventory.bin_holds_stock", "A bin that holds stock is not archived: move the stock first.");

    public static readonly Error Required = Error.Validation("inventory.bin_required", "This store has bins: say which bin each line goes into.");

    public static readonly Error Unknown = Error.Validation("inventory.bin_unknown", "Choose a bin of this store that is in use; a store without bins takes none.");

    private Bin(BinId id)
        : base(id)
    {
    }

    // EF Core
    private Bin()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    /// <summary>Trimmed, in capitals; one of each in a store.</summary>
    public string Code { get; private set; } = null!;

    public string? Name { get; private set; }

    public BinStatus Status { get; private set; }

    public static Result<Bin> Add(TimeProvider clock, Warehouse store, BinSheet sheet, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(sheet);
        var code = Tidy(sheet.Code);
        if (code.Length is 0 or > CodeMaxLength || !code.All(Allowed))
        {
            return CodeInvalid;
        }

        var name = string.IsNullOrWhiteSpace(sheet.Name) ? null : sheet.Name.Trim();
        if (name?.Length > NameMaxLength)
        {
            return NameInvalid;
        }

        var bin = new Bin(EntityId.New<BinId>(clock)) { TenantId = store.TenantId, WarehouseId = store.Id, Code = code, Name = name, Status = BinStatus.Active };
        bin.Raise(new BinAdded(bin.Id.Value, store.Id.Value, code, actor) { OccurredAt = clock.GetUtcNow() });
        return bin;
    }

    /// <summary>A bin code as it is kept.</summary>
    public static string Tidy(string? code) => (code ?? string.Empty).Trim().ToUpperInvariant();

    /// <summary>False when it was archived already.</summary>
    public bool Archive(TimeProvider clock, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status == BinStatus.Archived)
        {
            return false;
        }

        Status = BinStatus.Archived;
        Raise(new BinArchived(Id.Value, WarehouseId.Value, Code, actor) { OccurredAt = clock.GetUtcNow() });
        return true;
    }

    private static bool Allowed(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_';
}

/// <summary>How much of an item, in one lot or none, a bin holds; a bin only places stock, value stays on the balance. Tenant-owned (RLS).</summary>
public sealed class StockPlacement : ITenantOwned
{
    private StockPlacement()
    {
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    public StockItemId ItemId { get; private set; }

    public BinId BinId { get; private set; }

    /// <summary>The lot, or empty for stock without one.</summary>
    public string Lot { get; private set; } = string.Empty;

    public decimal Quantity { get; private set; }

    public static StockPlacement Empty(TimeProvider clock, Warehouse store, StockPlace place, (BinId Bin, string? Lot) where)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(store);
        return new()
        {
            Id = Guid.CreateVersion7(clock.GetUtcNow()),
            TenantId = store.TenantId,
            WarehouseId = place.WarehouseId,
            ItemId = place.ItemId,
            BinId = where.Bin,
            Lot = where.Lot ?? string.Empty,
        };
    }

    public void Add(decimal quantity) => Quantity += quantity;

    public static readonly Error NotEnough = Error.Conflict("inventory.stock_short_in_bin", "This bin holds less of this item than is asked for.");

    /// <summary>Takes stock out of the bin; refused when it holds less.</summary>
    public Result<bool> Take(decimal quantity)
    {
        if (quantity > Quantity)
        {
            return NotEnough;
        }

        Quantity -= quantity;
        return true;
    }
}
