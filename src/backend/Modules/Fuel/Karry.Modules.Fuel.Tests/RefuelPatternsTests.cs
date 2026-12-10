using System.Globalization;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Fuel.Application;

namespace Karry.Modules.Fuel.Tests;

/// <summary>
/// The rules of a refuel that look beyond the record (US-P3-FUEL-03, ADR-0036 §3): outside the site's hours (RULE-FUEL-07),
/// the meter barely moved since the machine's last refuel (RULE-FUEL-06), several small refuels in a short time
/// (RULE-FUEL-08). Each is positive and negative, at its boundary, and a switched-off rule judges nothing.
/// </summary>
[Trait("Story", "US-P3-FUEL-03")]
public sealed class RefuelPatternsTests(FuelHost host) : IClassFixture<FuelHost>
{
    private static readonly Guid Receiver = Guid.CreateVersion7();

    private sealed record Refuel(Guid Machine, Guid Meter, decimal Litres, double HoursAgo, decimal? Reading = null);

    private static JsonObject Record(Guid storage, Refuel refuel)
    {
        var record = new JsonObject
        {
            ["dispenseId"] = Guid.CreateVersion7().ToString(),
            ["storageId"] = storage.ToString(),
            ["assetId"] = refuel.Machine.ToString(),
            ["litres"] = refuel.Litres,
            ["totalizerBefore"] = 5000,
            ["totalizerAfter"] = 5000 + refuel.Litres,
            ["at"] = DateTimeOffset.UtcNow.AddHours(-refuel.HoursAgo).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
            ["totalizerBeforePhoto"] = "sha256:" + new string('1', 64),
            ["totalizerAfterPhoto"] = "sha256:" + new string('2', 64),
        };
        if (refuel.Reading is { } reading)
        {
            record["meterId"] = refuel.Meter.ToString();
            record["meterReading"] = reading;
            record["meterPhoto"] = "sha256:" + new string('3', 64);
        }

        return record;
    }

    private static async Task<(HandlerOutcome Outcome, Guid Id)> SendAsync(FuelYard yard, Refuel refuel)
    {
        var record = Record(yard.StorageId, refuel);
        var outcome = await yard.Tablet.SendAsync(RecordDispense.Name, yard.Tablet.CoSigned(record, DispenseRecord.Type, "dispenseId", Receiver));
        return (outcome, Guid.Parse(record["dispenseId"]!.GetValue<string>()));
    }

    private static IReadOnlyList<string> FlagsOf(HandlerOutcome outcome) => outcome is HandlerOutcome.Conflict conflict ? conflict.Flags : [];

    private IEnumerable<string> RaisedFor(Guid dispense) => host.Integrity.Raised.Where(r => r.Subject.Id == dispense).Select(r => r.Rule);

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-017")]
    public async Task A_refuel_while_the_site_was_not_working_raises_RULE_FUEL_07_unless_nothing_says_or_the_rule_is_off()
    {
        var yard = await FuelYard.CreateAsync(host);
        var machine = host.Assets.Add(yard.Tablet.Site, 400m);

        host.Hours.Say(false);
        var (closed, closedId) = await SendAsync(yard, new Refuel(machine, Guid.NewGuid(), 50m, 2));
        host.Hours.Say(null);
        var (unknown, unknownId) = await SendAsync(yard, new Refuel(machine, Guid.NewGuid(), 50m, 3));
        host.Hours.Say(true);
        var (open, openId) = await SendAsync(yard, new Refuel(machine, Guid.NewGuid(), 50m, 4));
        host.Hours.Say(false);
        host.Integrity.Set("RULE-FUEL-07", enabled: false, new Dictionary<string, decimal> { ["hoursMarginMinutes"] = 30m });
        var (off, offId) = await SendAsync(yard, new Refuel(machine, Guid.NewGuid(), 50m, 5));
        host.Integrity.Set("RULE-FUEL-07", enabled: true, new Dictionary<string, decimal> { ["hoursMarginMinutes"] = 30m });
        host.Hours.Say(true);

        FlagsOf(closed).Should().Equal("REFUEL_OUT_OF_HOURS");
        RaisedFor(closedId).Should().Equal("RULE-FUEL-07");
        host.Integrity.Raised.Single(r => r.Subject.Id == closedId).Finding.Details.Should().ContainKey("at").And.Contain(new KeyValuePair<string, string>("margin", "30"));
        new[] { unknown, open, off }.Should().AllSatisfy(o => o.Should().BeOfType<HandlerOutcome.Accepted>());
        new[] { unknownId, openId, offId }.SelectMany(RaisedFor).Should().BeEmpty();
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-016")]
    public async Task A_refuel_with_the_meter_barely_moved_since_the_last_one_raises_RULE_FUEL_06_strictly_below_the_minimum()
    {
        var yard = await FuelYard.CreateAsync(host);
        var (machine, meter) = (host.Assets.Add(yard.Tablet.Site, 400m), Guid.CreateVersion7());

        var (first, _) = await SendAsync(yard, new Refuel(machine, meter, 150m, 6, 1000m));
        var (barely, barelyId) = await SendAsync(yard, new Refuel(machine, meter, 150m, 4, 1000.3m));
        var (exactly, exactlyId) = await SendAsync(yard, new Refuel(machine, meter, 150m, 2, 1000.8m));
        var (backwards, backwardsId) = await SendAsync(yard, new Refuel(machine, meter, 150m, 1, 900m));

        first.Should().BeOfType<HandlerOutcome.Accepted>("nothing before it to compare with");
        FlagsOf(barely).Should().Equal("NO_USAGE_SINCE_LAST_REFUEL");
        host.Integrity.Raised.Single(r => r.Subject.Id == barelyId && r.Rule == "RULE-FUEL-06").Finding.Details.Should()
            .Contain(new KeyValuePair<string, string>("previous", "1000")).And.Contain(new KeyValuePair<string, string>("current", "1000.3")).And.Contain(new KeyValuePair<string, string>("used", "0.3"));
        exactly.Should().BeOfType<HandlerOutcome.Accepted>("0.5 h since the last refuel is the minimum, not below it");
        backwards.Should().BeOfType<HandlerOutcome.Accepted>("a meter that went backwards is not a refuel without use");
        new[] { exactlyId, backwardsId }.SelectMany(RaisedFor).Should().BeEmpty();
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-019")]
    public async Task Three_small_refuels_of_one_machine_in_a_window_raise_RULE_FUEL_08_on_the_third()
    {
        var yard = await FuelYard.CreateAsync(host);
        var machine = host.Assets.Add(yard.Tablet.Site, 400m);

        var (old, _) = await SendAsync(yard, new Refuel(machine, Guid.NewGuid(), 20m, 20));
        var (one, _) = await SendAsync(yard, new Refuel(machine, Guid.NewGuid(), 20m, 8));
        var (big, _) = await SendAsync(yard, new Refuel(machine, Guid.NewGuid(), 200m, 6));
        var (two, twoId) = await SendAsync(yard, new Refuel(machine, Guid.NewGuid(), 99m, 4));
        var (three, threeId) = await SendAsync(yard, new Refuel(machine, Guid.NewGuid(), 30m, 2));

        new[] { old, one, big, two }.Should().AllSatisfy(o => o.Should().BeOfType<HandlerOutcome.Accepted>("a big one and one older than 12 h do not count"));
        RaisedFor(twoId).Should().BeEmpty();
        FlagsOf(three).Should().Equal("FREQUENT_SMALL_REFUELS");
        host.Integrity.Raised.Single(r => r.Subject.Id == threeId && r.Rule == "RULE-FUEL-08").Finding.Details.Should()
            .Contain(new KeyValuePair<string, string>("count", "3")).And.Contain(new KeyValuePair<string, string>("hours", "12")).And.Contain(new KeyValuePair<string, string>("small", "100"));
    }
}
