using Karry.Modules.Fuel.Domain;

namespace Karry.Modules.Fuel.Tests;

/// <summary>Fuel saved against a machine's own baseline (ADR-0053 §2), with the document's worked example.</summary>
public sealed class FuelSavingsTests
{
    private static readonly Guid Loader = Guid.Parse("0192f0c1-0000-7000-8000-00000000a001");

    private static readonly DateOnly May = new(2026, 5, 1);

    /// <summary>Three intervals a month at 10 h each, from February to April: 9 intervals at 12 L/h.</summary>
    private static List<BurnedStretch> Baseline() => [.. Enumerable.Range(2, 3).SelectMany(month => Month(month, 120m))];

    private static IEnumerable<BurnedStretch> Month(int month, decimal litres) =>
        Enumerable.Range(0, 3).Select(_ => Stretch(new DateOnly(2026, month, 1), litres));

    private static BurnedStretch Stretch(DateOnly month, decimal litres) =>
        new() { AssetId = Loader, MeterKind = "hours", Month = month, Litres = litres, Usage = 10m };

    [Fact]
    public void A_month_below_the_baseline_saves_the_difference_over_the_months_own_use()
    {
        var saving = FuelSavings.Of([.. Baseline(), .. Month(5, 105m)], May);

        var machine = saving.Machines.Should().ContainSingle().Subject;
        machine.BaselineMonths.Should().Equal(new DateOnly(2026, 2, 1), new DateOnly(2026, 3, 1), new DateOnly(2026, 4, 1));
        machine.Baseline.Rate.Should().Be(12m);
        machine.Month.Rate.Should().Be(10.5m);
        saving.SavedLitres.Should().Be(45m, "30 h at 12 L/h would be 360 L, and 315 L were burnt");
        saving.ValueAt(12_000m).Should().Be(540_000m);
        saving.ValueAt(null).Should().BeNull("without a price no value is claimed");
    }

    [Fact]
    public void A_month_above_the_baseline_is_a_negative_saving()
    {
        FuelSavings.Of([.. Baseline(), .. Month(5, 130m)], May).SavedLitres.Should().Be(-30m);
    }

    [Fact]
    public void The_baseline_stays_the_first_three_months_however_many_follow()
    {
        var saving = FuelSavings.Of([.. Baseline(), .. Month(5, 105m), .. Month(6, 105m)], new DateOnly(2026, 6, 1));

        saving.SavedLitres.Should().Be(45m, "May's lower rate does not move what June is compared with");
    }

    [Fact]
    public void A_machine_is_not_compared_before_three_months_and_eight_intervals()
    {
        var twoMonths = FuelSavings.Of([.. Month(3, 120m), .. Month(4, 120m), .. Month(5, 105m)], May);
        var sevenIntervals = FuelSavings.Of([.. Baseline().Skip(2), .. Month(5, 105m)], May);

        foreach (var saving in new[] { twoMonths, sevenIntervals })
        {
            saving.Machines.Should().BeEmpty();
            saving.MachinesWithoutBaseline.Should().Be(1);
            saving.SavedLitres.Should().Be(0m);
        }
    }

    [Fact]
    public void A_machine_with_no_use_in_the_month_is_not_counted_at_all()
    {
        var saving = FuelSavings.Of(Baseline(), May);

        saving.Machines.Should().BeEmpty();
        saving.MachinesWithoutBaseline.Should().Be(0);
    }

    [Fact]
    public void Kilometres_are_never_added_to_hours()
    {
        var kilometres = Month(5, 50m).Select(s => s with { MeterKind = "km" });

        var saving = FuelSavings.Of([.. Baseline(), .. Month(5, 105m), .. kilometres], May);

        saving.SavedLitres.Should().Be(45m);
        saving.MachinesWithoutBaseline.Should().Be(1);
    }

    [Theory]
    [InlineData(true, 1050)]
    [InlineData(false, 1000)]
    [InlineData(false, 990)]
    public void An_estimate_or_a_meter_that_did_not_advance_is_not_a_measured_stretch(bool estimated, int reading)
    {
        var meter = Guid.NewGuid();
        Refuel At(int day, decimal read) => new()
        {
            Id = Guid.NewGuid(),
            AssetId = Loader,
            AssetType = "loader",
            At = new DateTimeOffset(2026, 5, day, 8, 0, 0, TimeSpan.Zero),
            Litres = 100m,
            MeterId = meter,
            MeterReading = read,
        };
        var interval = new ConsumptionInterval(At(1, 1000m), At(2, reading)) { Estimated = estimated };

        BurnedStretch.Of(interval, "hours", May).Should().BeNull();
    }

    [Fact]
    public void A_measured_interval_becomes_a_stretch_of_its_closing_refuel()
    {
        var meter = Guid.NewGuid();
        var first = new Refuel { Id = Guid.NewGuid(), AssetId = Loader, AssetType = "loader", At = DateTimeOffset.UnixEpoch, Litres = 80m, MeterId = meter, MeterReading = 100m };
        var second = first with { Id = Guid.NewGuid(), Litres = 90m, MeterReading = 108m };

        BurnedStretch.Of(new ConsumptionInterval(first, second), "hours", May).Should()
            .BeEquivalentTo(new BurnedStretch { AssetId = Loader, MeterKind = "hours", Month = May, Litres = 90m, Usage = 8m });
    }
}
