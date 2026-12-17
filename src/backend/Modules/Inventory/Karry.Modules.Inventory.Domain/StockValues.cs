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
}

/// <summary>A line as it was received: what was counted, and what it is in the item's base unit and in money.</summary>
public sealed record ReceiptLine
{
    public required Guid ItemId { get; init; }

    public required string ItemCode { get; init; }

    public required ReceiptLineInput Entered { get; init; }

    /// <summary>In the item's base unit.</summary>
    public required decimal Quantity { get; init; }

    public required string Unit { get; init; }

    public required decimal Value { get; init; }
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

    public static readonly Error ItemTracked = Error.Validation("inventory.receipt_item_tracked", "Items followed by lot or serial number cannot be received yet.");

    /// <summary>The line of <paramref name="item"/>, checked and turned into its base unit, or why not.</summary>
    public static Result<ReceiptLine> Line(StockItem item, ReceiptLineInput input)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(input);
        if (Unusable(item) is { } refused)
        {
            return refused;
        }

        if (input.UnitPrice is not { } price || !InRange(price, 0, 4))
        {
            return PriceInvalid;
        }

        var factor = FactorOf(item.Sheet, input.Pack);
        return factor.IsSuccess ? Counted(item, input with { UnitPrice = price }, factor.Value) : factor.Error;
    }

    /// <summary>Money to four decimals, halves away from zero.</summary>
    public static decimal Money(decimal amount) => Math.Round(amount, 4, MidpointRounding.AwayFromZero);

    private static Error? Unusable(StockItem item)
    {
        if (item.IsArchived)
        {
            return ItemUnusable;
        }

        return item.Sheet.Tracking == "none" ? null : ItemTracked;
    }

    private static Result<decimal> FactorOf(ItemSheet sheet, string? pack)
    {
        if (string.IsNullOrWhiteSpace(pack))
        {
            return 1m;
        }

        var found = sheet.Packs.FirstOrDefault(one => string.Equals(one.Name, pack.Trim(), StringComparison.OrdinalIgnoreCase));
        return found is null ? PackUnknown : found.Quantity;
    }

    private static Result<ReceiptLine> Counted(StockItem item, ReceiptLineInput input, decimal factor)
    {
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
        };
    }

    private static bool InRange(decimal value, decimal least, int decimals) =>
        value >= least && value <= Most && decimal.Round(value, decimals) == value;
}
