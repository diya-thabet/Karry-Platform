using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>What a catalogue entry must say (US-P4-MNT-01 AC1).</summary>
[Trait("Story", "US-P4-MNT-01")]
public sealed class ComponentRulesTests
{
    private static ComponentInput Jaw() => new()
    {
        Name = "  Mâchoire fixe ",
        Category = "wear-part",
        AssetTypes = ["crusher-jaw"],
        Lives = [new LifeInput("tonnes", 90_000m), new LifeInput("hours", 1_200m)],
        Criticality = "a",
        Supplier = " Sandvik ",
        LeadTimeDays = 45,
        PartNumbers = [new PartNumberInput(" 442.9635-01 ", Original: true)],
        AbrasionSensitive = true,
    };

    private static Func<string, bool> Known => type => type is "crusher-jaw" or "excavator";

    private static Error Refused(ComponentInput input) => ComponentRules.Sheet(input, Known).Error!;

    [Fact]
    public void A_sheet_is_kept_trimmed_with_its_lives_in_the_order_of_their_units()
    {
        var sheet = ComponentRules.Sheet(Jaw(), Known).Value;

        sheet.Name.Should().Be("Mâchoire fixe");
        sheet.Criticality.Should().Be("A");
        sheet.Supplier.Should().Be("Sandvik");
        sheet.Lives.Should().Equal(new RatedLife("hours", 1_200m), new RatedLife("tonnes", 90_000m));
        sheet.PartNumbers.Should().Equal(new PartNumber("442.9635-01", Original: true));
        sheet.Unconfirmed.Should().BeFalse();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" a ")]
    public void A_name_is_2_to_80_characters(string name) =>
        Refused(Jaw() with { Name = name }).Should().Be(ComponentRules.NameInvalid);

    [Fact]
    public void The_category_the_criticality_and_the_machine_types_are_known_ones()
    {
        Refused(Jaw() with { Category = "gadget" }).Should().Be(ComponentRules.CategoryInvalid);
        Refused(Jaw() with { Criticality = "D" }).Should().Be(ComponentRules.CriticalityInvalid);
        Refused(Jaw() with { AssetTypes = [] }).Should().Be(ComponentRules.AssetTypesInvalid);
        Refused(Jaw() with { AssetTypes = ["submarine"] }).Should().Be(ComponentRules.AssetTypesInvalid);
    }

    [Theory]
    [InlineData("hours", 0)]
    [InlineData("hours", -5)]
    [InlineData("hours", 1.25)]
    [InlineData("hours", 10_000_001)]
    [InlineData("litres", 10)]
    public void A_rated_life_is_a_positive_amount_with_at_most_one_decimal_in_a_known_unit(string unit, double amount) =>
        Refused(Jaw() with { Lives = [new LifeInput(unit, (decimal)amount)] }).Should().Be(ComponentRules.LivesInvalid);

    [Fact]
    public void A_part_has_at_least_one_life_and_one_per_unit()
    {
        Refused(Jaw() with { Lives = [] }).Should().Be(ComponentRules.LivesInvalid);
        Refused(Jaw() with { Lives = [new LifeInput("hours", 1), new LifeInput("hours", 2)] }).Should().Be(ComponentRules.LivesInvalid);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(731)]
    public void A_lead_time_is_0_to_730_days_when_given(int days) =>
        Refused(Jaw() with { LeadTimeDays = days }).Should().Be(ComponentRules.LeadTimeInvalid);

    [Fact]
    public void Part_numbers_are_short_and_listed_once()
    {
        Refused(Jaw() with { PartNumbers = [new PartNumberInput("A-1", true), new PartNumberInput("a-1", false)] }).Should().Be(ComponentRules.PartNumbersInvalid);
        Refused(Jaw() with { PartNumbers = [new PartNumberInput(new string('9', 61), true)] }).Should().Be(ComponentRules.PartNumbersInvalid);
        Refused(Jaw() with { Supplier = new string('s', 101) }).Should().Be(ComponentRules.SupplierInvalid);
    }
}
