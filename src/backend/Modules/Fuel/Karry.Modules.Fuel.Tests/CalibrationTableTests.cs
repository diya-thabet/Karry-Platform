using System.Globalization;
using System.Text.Json;
using CsCheck;
using Karry.Modules.Fuel.Domain;
using Karry.Testing;

namespace Karry.Modules.Fuel.Tests;

/// <summary>Dips to litres (US-P3-FUEL-01 AC1, ADR-0046 §1).</summary>
[Trait("Story", "US-P3-FUEL-01")]
public sealed class CalibrationTableTests
{
    private static CalibrationTable Table(params (decimal Cm, decimal Litres)[] points) =>
        CalibrationTable.From([.. points.Select(p => new CalibrationPoint(p.Cm, p.Litres))]).Value;

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-003")]
    public void A_dip_between_two_points_is_interpolated_and_the_ends_are_in_the_table()
    {
        var table = Table((0, 0), (25, 1040), (50, 2840));

        table.LitresAt(0).Value.Should().Be(0);
        table.LitresAt(25).Value.Should().Be(1040);
        table.LitresAt(37.5m).Value.Should().Be(1940);
        table.LitresAt(50).Value.Should().Be(2840);
        Table((0, 0), (30, 100)).LitresAt(10).Value.Should().Be(33.33m, "to 0.01 L at the reading");
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-009")]
    public void A_table_that_does_not_rise_in_both_columns_is_refused()
    {
        Refused((0, 0), (10, 100), (20, 100)).Should().Be(CalibrationTable.NotIncreasing);
        Refused((0, 0), (10, 100), (20, 90)).Should().Be(CalibrationTable.NotIncreasing);
        Refused((0, 0), (10, 100), (10, 120)).Should().Be(CalibrationTable.NotIncreasing);
        Refused((10, 100), (0, 0)).Should().Be(CalibrationTable.NotIncreasing);
        Refused((0, 0)).Should().Be(CalibrationTable.TooShort);
        Refused((0, 0), (10.05m, 100)).Should().Be(CalibrationTable.ValueInvalid, "a dipstick reads to 0.1 cm");
        Refused((0, 0), (10, 100.001m)).Should().Be(CalibrationTable.ValueInvalid);
        Refused((-1, 0), (10, 100)).Should().Be(CalibrationTable.ValueInvalid);
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-010")]
    public void A_dip_outside_the_table_is_refused()
    {
        var table = Table((5, 50), (10, 100));

        table.LitresAt(4.9m).Error.Should().Be(CalibrationTable.DipOutOfRange);
        table.LitresAt(10.1m).Error.Should().Be(CalibrationTable.DipOutOfRange);
    }

    [Fact]
    public void Litres_never_fall_as_the_dip_rises()
    {
        var steps = Gen.Select(Gen.Int[1, 400], Gen.Int[1, 500_000]).Array[2, 12];
        steps.Sample(rises =>
        {
            decimal cm = 0, litres = 0;
            var table = Table([.. rises.Select(rise => (cm += rise.Item1 / 10m, litres += rise.Item2 / 100m))]);
            var (first, last) = (table.Points[0].DipCm, table.Points[^1].DipCm);
            var read = Enumerable.Range(0, (int)((last - first) * 10) + 1).Select(i => table.LitresAt(first + (i / 10m)).Value).ToList();

            return read.Zip(read.Skip(1)).All(pair => pair.First <= pair.Second) && read[0] == table.Points[0].Litres && read[^1] == table.Points[^1].Litres;
        });
    }

    /// <summary>The P3.0 golden month's tanks and daily dips give exactly the litres its oracle wrote down (ADR-0046).</summary>
    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-003")]
    public async Task The_golden_months_dips_read_to_the_litres_of_its_oracle()
    {
        var path = Path.Combine(PostgresServer.RepositoryRoot(), "tests", "vectors", "fuel-golden-month.json");
        using var month = JsonDocument.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        var tables = month.RootElement.GetProperty("storages").EnumerateArray().ToDictionary(
            s => s.GetProperty("id").GetString()!,
            s => Table([.. s.GetProperty("calibration").EnumerateArray().Select(p => (Number(p[0]), Number(p[1])))]));
        var closings = month.RootElement.GetProperty("golden").GetProperty("days").EnumerateArray()
            .ToDictionary(d => $"{d.GetProperty("storage_id").GetString()} {d.GetProperty("day").GetString()}", d => Number(d.GetProperty("closing")));

        var read = month.RootElement.GetProperty("dips").EnumerateArray().ToDictionary(
            d => $"{d.GetProperty("storage_id").GetString()} {d.GetProperty("at").GetString()![..10]}",
            d => tables[d.GetProperty("storage_id").GetString()!].LitresAt(Number(d.GetProperty("dip_cm"))).Value);

        read.Should().HaveCount(closings.Count).And.BeEquivalentTo(closings);
    }

    private static decimal Number(JsonElement text) => decimal.Parse(text.GetString()!, CultureInfo.InvariantCulture);

    private static SharedKernel.Results.Error Refused(params (decimal Cm, decimal Litres)[] points) =>
        CalibrationTable.From([.. points.Select(p => new CalibrationPoint(p.Cm, p.Litres))]).Error!;
}
