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

    public static readonly Error NotEnough = Error.Conflict("inventory.stock_short", "The store holds less of this item than is asked for.");

    /// <summary>
    /// Takes <paramref name="quantity"/> out and says what it was worth: its share of the value, and everything that is
    /// left when the last unit goes, so that no value stays on a store with no stock (ADR-0058 §1).
    /// </summary>
    public Result<decimal> Issue(decimal quantity)
    {
        if (quantity <= 0 || quantity > Quantity)
        {
            return NotEnough;
        }

        var taken = quantity == Quantity ? Value : Math.Min(Value, StockRules.Money(Value * quantity / Quantity));
        Quantity -= quantity;
        Value -= taken;
        return taken;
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

    /// <summary>A line issued: one entry, negative, at what it cost out of the store; one for each piece when it has serial numbers.</summary>
    public static IEnumerable<StockEntry> Issued(TimeProvider clock, StockIssue issue, IssueLine line)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(issue);
        ArgumentNullException.ThrowIfNull(line);
        if (line.Serials.Count == 0)
        {
            return [Left(clock, issue, line)];
        }

        // Each piece takes an equal share; the last takes what is left, so the pieces add up to the line.
        var share = StockRules.Money(line.Value / line.Serials.Count);
        return line.Serials.Select((serial, at) =>
        {
            var piece = Left(clock, issue, line);
            (piece.Serial, piece.Quantity, piece.Value) = (serial, -1m, at == line.Serials.Count - 1 ? -(line.Value - (share * at)) : -share);
            return piece;
        });
    }

    private static StockEntry Left(TimeProvider clock, StockIssue issue, IssueLine line) =>
        Entry(clock, (issue.TenantId, issue.WarehouseId, issue.Currency), ("issue", issue.Id.Value, issue.IssuedAt), (line.ItemId, line.Unit, -line.Quantity, -line.Value, line.Lot, line.BinId));

    private static StockEntry Of(TimeProvider clock, GoodsReceipt receipt, ReceiptLine line) =>
        Entry(
            clock,
            (receipt.TenantId, receipt.WarehouseId, receipt.Currency),
            (receipt.OpeningId is null ? "receipt" : "opening", receipt.OpeningId ?? receipt.Id.Value, receipt.PostedAt),
            (line.ItemId, line.Unit, line.Quantity, line.Value, line.Lot, line.BinId));

    private static StockEntry Entry(
        TimeProvider clock, (TenantId Tenant, WarehouseId Store, string Currency) books, (string Kind, Guid Id, DateTimeOffset At) document, (Guid ItemId, string Unit, decimal Quantity, decimal Value, string? Lot, Guid? Bin) line) => new()
        {
            Id = Guid.CreateVersion7(clock.GetUtcNow()),
            TenantId = books.Tenant,
            WarehouseId = books.Store,
            ItemId = new StockItemId(line.ItemId),
            Quantity = line.Quantity,
            Unit = line.Unit,
            Value = line.Value,
            Currency = books.Currency,
            DocumentKind = document.Kind,
            DocumentId = document.Id,
            Lot = line.Lot,
            BinId = line.Bin,
            PostedAt = document.At,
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

    public static readonly Error NotEnough = Error.Conflict("inventory.stock_short_in_lot", "The lot holds less of this item than is asked for.");

    /// <summary>Takes stock out of the lot; refused when it holds less.</summary>
    public Result<bool> Take(decimal quantity)
    {
        if (Quantity < quantity)
        {
            return NotEnough;
        }

        Quantity -= quantity;
        return true;
    }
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
