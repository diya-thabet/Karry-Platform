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
    public void A_lot_is_given_for_items_followed_by_lot_and_no_other()
    {
        StockRules.Line(Item("lot"), Input(2, 1, null)).Error.Should().Be(Batch.LotInvalid);
        StockRules.Line(Item("none"), Input(2, 1, null) with { Lot = "L1" }).Error.Should().Be(Batch.LotInvalid);
    }

    public static TheoryData<ReceiptLineInput> WrongSerials =>
    [
        Input(2, 1, null) with { Serials = ["A1"] },
        Input(2, 1, null) with { Serials = ["A1", " a1 "] },
        Input(1.5m, 1, null) with { Serials = ["A1"] },
    ];

    [Theory]
    [MemberData(nameof(WrongSerials))]
    public void Serial_numbers_are_one_per_piece_each_once(ReceiptLineInput input) =>
        StockRules.Line(Item("serial"), input).Error.Should().Be(Batch.SerialsInvalid);

    [Fact]
    public void Items_not_followed_by_serial_number_take_none() =>
        StockRules.Line(Item("none"), Input(1, 1, null) with { Serials = ["A1"] }).Error.Should().Be(Batch.SerialsInvalid);

    [Fact]
    public void Lot_and_serial_numbers_are_kept_trimmed_and_in_capitals()
    {
        var lot = StockRules.Line(Item("lot"), Input(2, 1, null) with { Lot = " l-7 " }).Value;
        var serials = StockRules.Line(Item("serial"), Input(2, 1, null) with { Serials = [" ab-1", "ab-2 "] }).Value;

        lot.Lot.Should().Be("L-7");
        serials.Serials.Should().Equal("AB-1", "AB-2");
    }

    [Fact]
    public void A_line_posted_before_bins_were_kept_has_none()
    {
        const string Stored = """{"ItemId":"0192f0c1-0000-7000-8000-000000000701","ItemCode":"HUILE","Entered":{"ItemId":"0192f0c1-0000-7000-8000-000000000701","Quantity":2,"Pack":null,"UnitPrice":3,"Lot":"L1","Serials":null},"Quantity":2,"Unit":"l","Value":6,"Lot":"L1","Serials":[]}""";

        var line = System.Text.Json.JsonSerializer.Deserialize<ReceiptLine>(Stored)!;

        (line.BinId, line.Entered.BinId, line.Lot).Should().Be((null, null, "L1"));
    }

    [Fact]
    public void A_line_posted_before_lots_were_kept_is_still_read()
    {
        const string Stored = """{"ItemId":"0192f0c1-0000-7000-8000-000000000701","ItemCode":"HUILE","Entered":{"ItemId":"0192f0c1-0000-7000-8000-000000000701","Quantity":2,"Pack":null,"UnitPrice":3},"Quantity":2,"Unit":"l","Value":6}""";

        var line = System.Text.Json.JsonSerializer.Deserialize<ReceiptLine>(Stored)!;

        (line.Lot, line.Serials.Count, line.Value).Should().Be((null, 0, 6m));
    }

    private static ReceiptLineInput Input(decimal quantity, decimal price, string? pack) =>
        new() { ItemId = Guid.NewGuid(), Quantity = quantity, UnitPrice = price, Pack = pack };

    /// <summary>A counted part, followed as asked.</summary>
    private static StockItem Item(string tracking) => StockItem.Create(
        TimeProvider.System,
        new TenantId(Guid.NewGuid()),
        ItemSheet.Of(new ItemInput { Code = "PIECE", Name = "Pièce", Category = "spare-part", Unit = "pcs", Tracking = tracking }).Value,
        "test");

    private static StockItem Oil()
    {
        var sheet = ItemSheet.Of(new ItemInput
        {
            Code = "HUILE",
            Name = "Huile",
            Category = "lubricant",
            Unit = "l",
            Packs = [new ItemPack("Fût", 208.198m)],
        }).Value;
        return StockItem.Create(TimeProvider.System, new TenantId(Guid.NewGuid()), sheet, "test");
    }
}
