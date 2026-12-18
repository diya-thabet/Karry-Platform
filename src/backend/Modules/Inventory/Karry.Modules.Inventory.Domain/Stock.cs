using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Domain;

/// <summary>Where stock is: an item in a store.</summary>
public readonly record struct StockPlace(WarehouseId WarehouseId, StockItemId ItemId);

/// <summary>A quantity of stock and what it is worth, each with its unit (ADR-0057 §1).</summary>
public sealed record StockAmount
{
    public required decimal Quantity { get; init; }

    public required string Unit { get; init; }

    public required decimal Value { get; init; }

    public required string Currency { get; init; }
}

/// <summary>
/// What a store holds of an item: the sum of its entries, kept to be read fast. Never below zero (ADR-0057 §5).
/// Tenant-owned (RLS).
/// </summary>
public sealed class StockBalance : ITenantOwned
{
    public static readonly Error CurrencyChanged = Error.Conflict(
        "inventory.stock_currency_changed", "This store's stock is valued in another currency than the site now uses.");

    private StockBalance()
    {
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    public StockItemId ItemId { get; private set; }

    public string Unit { get; private set; } = null!;

    public string Currency { get; private set; } = null!;

    public decimal Quantity { get; private set; }

    public decimal Value { get; private set; }

    /// <summary>The weighted average cost of one base unit, to four decimals (ADR-0057 §3).</summary>
    public decimal AverageCost => Quantity == 0 ? 0 : StockRules.Money(Value / Quantity);

    public static StockBalance Empty(TimeProvider clock, Warehouse store, StockPlace place, StockAmount first)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(first);
        return new()
        {
            Id = Guid.CreateVersion7(clock.GetUtcNow()),
            TenantId = store.TenantId,
            WarehouseId = place.WarehouseId,
            ItemId = place.ItemId,
            Unit = first.Unit,
            Currency = first.Currency,
        };
    }

    public Result<bool> Receive(StockAmount amount)
    {
        ArgumentNullException.ThrowIfNull(amount);
        if (amount.Currency != Currency)
        {
            return CurrencyChanged;
        }

        Quantity += amount.Quantity;
        Value += amount.Value;
        return true;
    }
}

/// <summary>One movement of stock (US-P5-INV-08): added, never changed or deleted. Tenant-owned (RLS).</summary>
public sealed class StockEntry : ITenantOwned
{
    private StockEntry()
    {
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    public StockItemId ItemId { get; private set; }

    public decimal Quantity { get; private set; }

    public string Unit { get; private set; } = null!;

    public decimal Value { get; private set; }

    public string Currency { get; private set; } = null!;

    /// <summary>The kind of document that moved the stock, e.g. <c>receipt</c>.</summary>
    public string DocumentKind { get; private set; } = null!;

    public Guid DocumentId { get; private set; }

    public string? Lot { get; private set; }

    public string? Serial { get; private set; }

    public Guid? BinId { get; private set; }

    public DateTimeOffset PostedAt { get; private set; }

    /// <summary>A received line: one entry, or one for each serial number at the price of one.</summary>
    public static IEnumerable<StockEntry> Received(TimeProvider clock, GoodsReceipt receipt, ReceiptLine line)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(line);
        if (line.Serials.Count == 0)
        {
            return [Of(clock, receipt, line)];
        }

        return line.Serials.Select(serial =>
        {
            var piece = Of(clock, receipt, line);
            (piece.Serial, piece.Quantity, piece.Value) = (serial, 1m, StockRules.Money(line.Value / line.Quantity));
            return piece;
        });
    }

    private static StockEntry Of(TimeProvider clock, GoodsReceipt receipt, ReceiptLine line) => new()
    {
        Id = Guid.CreateVersion7(clock.GetUtcNow()),
        TenantId = receipt.TenantId,
        WarehouseId = receipt.WarehouseId,
        ItemId = new StockItemId(line.ItemId),
        Quantity = line.Quantity,
        Unit = line.Unit,
        Value = line.Value,
        Currency = receipt.Currency,
        DocumentKind = receipt.OpeningId is null ? "receipt" : "opening",
        DocumentId = receipt.OpeningId ?? receipt.Id.Value,
        Lot = line.Lot,
        BinId = line.BinId,
        PostedAt = receipt.PostedAt,
    };
}

/// <summary>How much of a lot a store holds; the lots of an item add up to its balance. Tenant-owned (RLS).</summary>
public sealed class StockLot : ITenantOwned
{
    private StockLot()
    {
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    public StockItemId ItemId { get; private set; }

    public string Lot { get; private set; } = null!;

    public decimal Quantity { get; private set; }

    public static StockLot Empty(TimeProvider clock, Warehouse store, StockPlace place, string lot)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(store);
        return new() { Id = Guid.CreateVersion7(clock.GetUtcNow()), TenantId = store.TenantId, WarehouseId = place.WarehouseId, ItemId = place.ItemId, Lot = lot };
    }

    public void Add(decimal quantity) => Quantity += quantity;
}

/// <summary>A piece followed by serial number that is in stock, and where; one of each number per item. Tenant-owned (RLS).</summary>
public sealed class StockSerial : ITenantOwned
{
    private StockSerial()
    {
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public StockItemId ItemId { get; private set; }

    public string Serial { get; private set; } = null!;

    public WarehouseId WarehouseId { get; private set; }

    /// <summary>The bin it is in, when the store has bins.</summary>
    public Guid? BinId { get; private set; }

    public static StockSerial In(TimeProvider clock, Warehouse store, StockPlace place, (string Serial, Guid? Bin) piece)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(store);
        return new() { Id = Guid.CreateVersion7(clock.GetUtcNow()), TenantId = store.TenantId, WarehouseId = place.WarehouseId, ItemId = place.ItemId, Serial = piece.Serial, BinId = piece.Bin };
    }
}
