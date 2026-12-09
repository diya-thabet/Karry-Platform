using Karry.Modules.Fuel.Domain;

namespace Karry.Modules.Fuel.Tests;

/// <summary>
/// The reconciliation of a storage (US-P3-FUEL-04 AC2-AC3, ADR-0046 §3, GE-16): the variance, its percentage of the
/// period's throughput and when RULE-FUEL-04 fires, which needs more than the tolerance and more than the dipstick tells.
/// </summary>
[Trait("Story", "US-P3-FUEL-04")]
public sealed class ReconciliationTests
{
    private static ReconciliationFigures Figures(decimal opening, decimal delivered, decimal dispensed, decimal closing, decimal uncertainty = 0m) =>
        new() { Opening = opening, Delivered = delivered, Dispensed = dispensed, Closing = closing, DipUncertainty = uncertainty, TolerancePercent = 0.5m };

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-002")]
    public void The_worked_example_has_150_litres_unexplained_which_is_within_the_tolerance()
    {
        var result = Reconciliation.Of(Figures(20_000m, 30_000m, 41_800m, 8_050m));

        result.Variance.Should().Be(150m);
        result.BaseLitres.Should().Be(41_800m);
        result.VariancePercent.Should().Be(0.359m);
        result.ToleranceLitres.Should().Be(209m);
        result.Exceeds.Should().BeFalse();
    }

    [Theory]
    [InlineData(208.99, false)]
    [InlineData(209.00, false)]
    [InlineData(209.01, true)]
    [InlineData(-209.01, true)]
    [InlineData(-209.00, false)]
    public void The_tolerance_is_strict_on_either_side(double unexplained, bool flagged)
    {
        var gone = (decimal)unexplained;

        Reconciliation.Of(Figures(20_000m, 30_000m, 41_800m, 8_200m - gone)).Exceeds.Should().Be(flagged);
    }

    [Fact]
    public void A_loss_smaller_than_the_dipstick_can_tell_is_not_flagged_even_beyond_the_tolerance()
    {
        // 10 L missing on a quiet day: 5 % of 200 L, but one dip step is worth 8 L at each level.
        var quiet = Figures(1_000m, 0m, 200m, 790m);

        Reconciliation.Of(quiet).Exceeds.Should().BeTrue("without the dipstick's limit it would be flagged");
        Reconciliation.Of(quiet with { DipUncertainty = 16m }).Exceeds.Should().BeFalse();
        Reconciliation.Of(quiet with { DipUncertainty = 9.99m }).Exceeds.Should().BeTrue();
    }

    [Fact]
    public void With_nothing_dispensed_the_percentage_is_of_the_opening()
    {
        var result = Reconciliation.Of(Figures(10_000m, 0m, 0m, 9_900m));

        result.BaseLitres.Should().Be(10_000m);
        result.VariancePercent.Should().Be(1m);
        result.Exceeds.Should().BeTrue();
    }

    [Fact]
    public void An_empty_storage_with_nothing_moving_has_no_percentage_and_no_flag()
    {
        var result = Reconciliation.Of(Figures(0m, 0m, 0m, 0m));

        result.VariancePercent.Should().BeNull();
        result.Exceeds.Should().BeFalse();
    }

    [Fact]
    public void Fuel_found_that_nobody_declared_is_a_negative_variance()
    {
        var result = Reconciliation.Of(Figures(1_000m, 0m, 100m, 950m));

        result.Variance.Should().Be(-50m);
        result.Exceeds.Should().BeTrue();
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-002")]
    public void The_identity_holds_to_the_hundredth_of_a_litre_for_random_periods()
    {
        var random = new Random(20261209);
        for (var run = 0; run < 2_000; run++)
        {
            decimal Litres(int max) => random.Next(0, max * 100) / 100m;
            var (opening, delivered, dispensed) = (Litres(20_000), Litres(30_000), Litres(40_000));
            var missing = Litres(300);
            var closing = opening + delivered - dispensed - missing;

            var result = Reconciliation.Of(Figures(opening, delivered, dispensed, closing));

            result.Variance.Should().Be(missing, $"run {run}: opening {opening} + delivered {delivered} - dispensed {dispensed} - closing {closing}");
            Reconciliation.Of(Figures(opening, delivered, dispensed, closing + missing)).Variance.Should().Be(0m);
        }
    }

    [Fact]
    public void One_dip_step_is_worth_what_the_table_gives_and_the_top_looks_down()
    {
        var table = CalibrationTable.From([new(0m, 0m), new(100m, 10_000m), new(200m, 30_000m)]).Value;

        table.StepLitresAt(42.5m).Value.Should().Be(10m);
        table.StepLitresAt(150m).Value.Should().Be(20m);
        table.StepLitresAt(200m).Value.Should().Be(20m, "at the top it is the step below");
        table.StepLitresAt(0m).Value.Should().Be(10m);
        table.StepLitresAt(250m).IsSuccess.Should().BeFalse();
    }
}
