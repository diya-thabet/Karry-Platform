using Karry.Modules.Inventory.Domain;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Tests;

/// <summary>US-P5-INV-04: how a receipt line is counted and priced (ADR-0057 §3, §6).</summary>
[Trait("Story", "US-P5-INV-04")]
public sealed class StockRulesTests
{
    [Fact]
    public void A_line_in_packs_becomes_base_units_and_is_worth_the_packs_at_their_price()
    {
        var line = StockRules.Line(Oil(), Input(3, 1000.5m, "fût")).Value;

        line.Quantity.Should().Be(624.594m);
        line.Unit.Should().Be("l");
        line.Value.Should().Be(3001.5m);
    }

    [Theory]
    [InlineData(0, 1, null, "inventory.receipt_quantity_invalid")]
    [InlineData(1.2345, 1, null, "inventory.receipt_quantity_invalid")]
    [InlineData(1, -1, null, "inventory.receipt_price_invalid")]
    [InlineData(1, 0.00001, null, "inventory.receipt_price_invalid")]
    [InlineData(1, 1, "Carton", "inventory.receipt_pack_unknown")]
    [InlineData(0.001, 1, "Fût", "inventory.receipt_quantity_invalid")]
    public void A_line_that_cannot_be_counted_is_refused(double quantity, double price, string? pack, string error)
    {
        var line = StockRules.Line(Oil(), Input((decimal)quantity, (decimal)price, pack));

        line.Error!.Code.Should().Be(error);
    }

    [Fact]
    public void An_item_followed_by_lot_waits_for_lots()
    {
        var line = StockRules.Line(Oil("lot"), Input(1, 1, null));

        line.Error.Should().Be(StockRules.ItemTracked);
    }

    private static ReceiptLineInput Input(decimal quantity, decimal price, string? pack) =>
        new() { ItemId = Guid.NewGuid(), Quantity = quantity, UnitPrice = price, Pack = pack };

    private static StockItem Oil(string tracking = "none")
    {
        var sheet = ItemSheet.Of(new ItemInput
        {
            Code = "HUILE",
            Name = "Huile",
            Category = "lubricant",
            Unit = "l",
            Tracking = tracking,
            Packs = [new ItemPack("Fût", 208.198m)],
        }).Value;
        return StockItem.Create(TimeProvider.System, new TenantId(Guid.NewGuid()), sheet, "test");
    }
}
