using Karry.SharedKernel.Results;

namespace Karry.Modules.Inventory.Domain;

/// <summary>A line of a receipt as a person gives it: how many, of the item or of one of its packs, at what price each.</summary>
public sealed record ReceiptLineInput
{
    public Guid ItemId { get; init; }

    public decimal Quantity { get; init; }

    /// <summary>One of the item's packs; null when the quantity is in the item's base unit.</summary>
    public string? Pack { get; init; }

    /// <summary>The price of one unit, or of one pack.</summary>
    public decimal? UnitPrice { get; init; }

    /// <summary>For an item followed by lot.</summary>
    public string? Lot { get; init; }

    /// <summary>For an item followed by serial number: one per piece.</summary>
    public IReadOnlyList<string>? Serials { get; init; }

    /// <summary>The bin it is put in; the store has bins or it has none.</summary>
    public Guid? BinId { get; init; }
}

/// <summary>A line of a posted document: an item, how many in its base unit, what that is worth, and which pieces of it.</summary>
public interface IStockLine
{
    Guid ItemId { get; }

    decimal Quantity { get; }

    string Unit { get; }

    decimal Value { get; }

    string? Lot { get; }

    IReadOnlyList<string> Serials { get; }

    Guid? BinId { get; }
}

/// <summary>A line as it was received: what was counted, and what it is in the item's base unit and in money.</summary>
public sealed record ReceiptLine : IStockLine
{
    public required Guid ItemId { get; init; }

    public required string ItemCode { get; init; }

    public required ReceiptLineInput Entered { get; init; }

    /// <summary>In the item's base unit.</summary>
    public required decimal Quantity { get; init; }

    public required string Unit { get; init; }

    public required decimal Value { get; init; }

    // Not required: a receipt posted before lots were kept has neither.
    public string? Lot { get; init; }

    public IReadOnlyList<string> Serials { get; init; } = [];

    public Guid? BinId { get; init; }
}

/// <summary>The rules of quantities and prices (ADR-0057 §6).</summary>
public static class StockRules
{
    /// <summary>What stock costs: commercial data, masked for roles that do not need it.</summary>
    public const string CostField = "inventory.stock.cost";

    public const decimal Most = 1_000_000_000m;

    public static readonly Error QuantityInvalid = Error.Validation("inventory.receipt_quantity_invalid", "A quantity is more than zero, to three decimals of the base unit.");

    public static readonly Error PriceInvalid = Error.Validation("inventory.receipt_price_invalid", "A price is zero or more, to four decimals.");

    public static readonly Error PackUnknown = Error.Validation("inventory.receipt_pack_unknown", "This item has no pack of that name.");

    public static readonly Error ItemUnusable = Error.Validation("inventory.receipt_item_unusable", "Choose an item of the company that is in use.");

    /// <summary>The line of <paramref name="item"/>, checked and turned into its base unit, or why not.</summary>
    public static Result<ReceiptLine> Line(StockItem item, ReceiptLineInput input)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(input);
        if (item.IsArchived)
        {
            return ItemUnusable;
        }

        if (input.UnitPrice is not { } price || !InRange(price, 0, 4))
        {
            return PriceInvalid;
        }

        var factor = FactorOf(item.Sheet, input.Pack);
        if (!factor.IsSuccess)
        {
            return factor.Error;
        }

        var batch = Batch.Of(item.Sheet, input);
        return batch.IsSuccess ? Counted(item, (input with { UnitPrice = price }, batch.Value), factor.Value) : batch.Error;
    }

    /// <summary>How many of the item's base unit a count of units or packs is, or why it is not a quantity.</summary>
    public static Result<decimal> BaseQuantity(StockItem item, decimal quantity, string? pack)
    {
        ArgumentNullException.ThrowIfNull(item);
        var factor = FactorOf(item.Sheet, pack);
        if (!factor.IsSuccess)
        {
            return factor.Error;
        }

        return InRange(quantity, 0.001m, 3) && InRange(quantity * factor.Value, 0.001m, 3) ? quantity * factor.Value : QuantityInvalid;
    }

    /// <summary>Money to four decimals, halves away from zero.</summary>
    public static decimal Money(decimal amount) => Math.Round(amount, 4, MidpointRounding.AwayFromZero);

    /// <summary>What a part of a quantity is worth: its share of the value, and all that is left when it is the last of it.</summary>
    public static decimal Share(decimal quantity, (decimal Quantity, decimal Value) left) =>
        quantity == left.Quantity ? left.Value : Math.Min(left.Value, Money(left.Value * quantity / left.Quantity));

    private static Result<decimal> FactorOf(ItemSheet sheet, string? pack)
    {
        if (string.IsNullOrWhiteSpace(pack))
        {
            return 1m;
        }

        var found = sheet.Packs.FirstOrDefault(one => string.Equals(one.Name, pack.Trim(), StringComparison.OrdinalIgnoreCase));
        return found is null ? PackUnknown : found.Quantity;
    }

    private static Result<ReceiptLine> Counted(StockItem item, (ReceiptLineInput Input, Batch Batch) line, decimal factor)
    {
        var (input, batch) = line;
        if (!InRange(input.Quantity, 0.001m, 3) || !InRange(input.Quantity * factor, 0.001m, 3))
        {
            return QuantityInvalid;
        }

        return new ReceiptLine
        {
            ItemId = item.Id.Value,
            ItemCode = item.Code,
            Entered = input,
            Quantity = input.Quantity * factor,
            Unit = item.Sheet.Unit,
            Value = Money(input.Quantity * input.UnitPrice!.Value),
            Lot = batch.Lot,
            Serials = batch.Serials,
            BinId = input.BinId,
        };
    }

    /// <summary>More than zero, to three decimals of the base unit.</summary>
    public static bool IsQuantity(decimal quantity) => InRange(quantity, 0.001m, 3);

    private static bool InRange(decimal value, decimal least, int decimals) =>
        value >= least && value <= Most && decimal.Round(value, decimals) == value;
}
