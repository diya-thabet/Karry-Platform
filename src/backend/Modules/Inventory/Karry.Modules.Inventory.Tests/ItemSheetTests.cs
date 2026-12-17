using Karry.Modules.Inventory.Domain;

namespace Karry.Modules.Inventory.Tests;

/// <summary>What an item must say (US-P5-INV-02, ADR-0056 §5-6).</summary>
[Trait("Story", "US-P5-INV-02")]
public sealed class ItemSheetTests
{
    private static ItemInput Filter => new()
    {
        Code = " fil-01 ",
        Name = "Filtre à huile",
        Category = "filter",
        Unit = "pcs",
        Tracking = "none",
        Criticality = "B",
    };

    [Fact]
    public void The_code_is_tidied_and_the_lists_kept()
    {
        var sheet = ItemSheet.Of(Filter with { PartNumbers = [new(" 1R-0750 ", true)], Packs = [new("Carton", 12m)] });

        sheet.Value.Code.Should().Be("FIL-01");
        sheet.Value.PartNumbers.Should().Equal(new ItemPartNumber("1R-0750", true));
        sheet.Value.Packs.Should().Equal(new ItemPack("Carton", 12m));
    }

    public static TheoryData<string, ItemInput> Wrong => new()
    {
        { "inventory.item_code_invalid", Filter with { Code = "a code" } },
        { "inventory.item_name_invalid", Filter with { Name = " " } },
        { "inventory.item_choice_unknown", Filter with { Unit = "box" } },
        { "inventory.item_choice_unknown", Filter with { Category = null } },
        { "inventory.item_serial_needs_pieces", Filter with { Unit = "l", Tracking = "serial" } },
        { "inventory.item_part_numbers_invalid", Filter with { PartNumbers = [new("A1", true), new("a1", false)] } },
        { "inventory.item_packs_invalid", Filter with { Packs = [new("Carton", 0m)] } },
        { "inventory.item_packs_invalid", Filter with { Packs = [new("Carton", 1.0005m)] } },
        { "inventory.item_packs_invalid", Filter with { Packs = [new("", 12m)] } },
    };

    [Theory]
    [MemberData(nameof(Wrong))]
    public void A_wrong_sheet_says_why(string code, ItemInput input) => ItemSheet.Of(input).Error!.Code.Should().Be(code);
}
