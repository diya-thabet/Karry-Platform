using System.Globalization;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Fuel.Application;

namespace Karry.Modules.Fuel.Tests;

/// <summary>
/// A refuel signed by the attendant and the person who received the fuel on one tablet (US-P3-FUEL-03, ADR-0046,
/// ADR-0052): kept whatever is off, with flags (RULE-FUEL-02 included); the wrong shape is refused for good.
/// </summary>
[Trait("Story", "US-P3-FUEL-03")]
public sealed class DispenseCommandTests(FuelHost host) : IClassFixture<FuelHost>
{
    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-011")]
    public async Task A_refuel_signed_by_two_people_is_stored_with_both_and_sent_again_stores_nothing_new()
    {
        var yard = await FuelYard.CreateAsync(host);
        var machine = host.Assets.Add(yard.Tablet.Site, 400m);
        var receiver = Guid.CreateVersion7();
        var dispense = Dispense(yard.StorageId, machine);
        var payload = yard.Tablet.CoSigned(dispense, DispenseRecord.Type, "dispenseId", receiver);

        var outcome = await yard.Tablet.SendAsync(RecordDispense.Name, payload);

        var id = Guid.Parse(dispense["dispenseId"]!.GetValue<string>());
        outcome.Should().Be(new HandlerOutcome.Accepted(id));
        var stored = (await Items(yard, "dispenses")).Single();
        (stored.GetProperty("litres").GetDecimal(), stored.GetProperty("totalizerBefore").GetDecimal(), stored.GetProperty("totalizerAfter").GetDecimal()).Should().Be((120m, 5000m, 5120m));
        (stored.GetProperty("signerId").GetGuid(), stored.GetProperty("receiverId").GetGuid()).Should().Be((yard.Tablet.Signer, receiver));
        stored.GetProperty("flags").GetArrayLength().Should().Be(0);

        (await yard.Tablet.SendAsync(RecordDispense.Name, payload)).Should().Be(new HandlerOutcome.Accepted(id));
        (await yard.Tablet.SendAsync(RecordDispense.Name, yard.Tablet.CoSigned(dispense, DispenseRecord.Type, "dispenseId", receiver))).Should().Be(new HandlerOutcome.Rejected("fuel.dispense_exists", false));
        (await Items(yard, "dispenses")).Should().ContainSingle();
    }

    [Fact]
    public async Task A_refuel_with_something_off_is_stored_with_its_flags_never_refused()
    {
        var yard = await FuelYard.CreateAsync(host);
        var receiver = Guid.CreateVersion7();
        var cases = new (string Flag, Guid Machine, Guid Receiver, decimal Litres)[]
        {
            ("LITRES_OVER_TANK", host.Assets.Add(yard.Tablet.Site, 100m), receiver, 106m),
            ("ASSET_UNKNOWN", Guid.NewGuid(), receiver, 50m),
            ("ASSET_NOT_ON_SITE", host.Assets.Add(Guid.NewGuid(), 400m), receiver, 50m),
            ("RECEIVER_IS_ATTENDANT", host.Assets.Add(yard.Tablet.Site, 400m), yard.Tablet.Signer, 50m),
        };

        foreach (var (flag, machine, to, litres) in cases)
        {
            var dispense = Dispense(yard.StorageId, machine);
            dispense["litres"] = litres;
            var outcome = await yard.Tablet.SendAsync(RecordDispense.Name, yard.Tablet.CoSigned(dispense, DispenseRecord.Type, "dispenseId", to));
            outcome.Should().BeOfType<HandlerOutcome.Conflict>(flag).Which.Flags.Should().Contain(flag);
        }

        var okMachine = host.Assets.Add(yard.Tablet.Site, 100m);
        var edge = Dispense(yard.StorageId, okMachine);
        edge["litres"] = 105m;
        (await yard.Tablet.SendAsync(RecordDispense.Name, yard.Tablet.CoSigned(edge, DispenseRecord.Type, "dispenseId", receiver))).Should().BeOfType<HandlerOutcome.Accepted>("5 % over is inside the tolerance");

        var turnedAway = Guid.CreateVersion7();
        host.Signers.TurnAway(turnedAway);
        var third = Dispense(yard.StorageId, okMachine);
        (await yard.Tablet.SendAsync(RecordDispense.Name, yard.Tablet.CoSigned(third, DispenseRecord.Type, "dispenseId", turnedAway))).Should().BeOfType<HandlerOutcome.Conflict>()
            .Which.Flags.Should().Contain("RECEIVER_NOT_ALLOWED");
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-001")]
    public async Task A_refuel_over_the_machines_tank_raises_RULE_FUEL_02_with_the_companys_margin_and_a_switched_off_rule_raises_nothing()
    {
        var yard = await FuelYard.CreateAsync(host);
        var receiver = Guid.CreateVersion7();
        var machine = host.Assets.Add(yard.Tablet.Site, 100m);
        var over = Dispense(yard.StorageId, machine);
        over["litres"] = 106m;

        var outcome = await yard.Tablet.SendAsync(RecordDispense.Name, yard.Tablet.CoSigned(over, DispenseRecord.Type, "dispenseId", receiver));

        outcome.Should().BeOfType<HandlerOutcome.Conflict>().Which.Flags.Should().Contain("LITRES_OVER_TANK");
        var raised = host.Integrity.Raised.Where(r => r.Subject.Id == Guid.Parse(over["dispenseId"]!.GetValue<string>())).Should().ContainSingle().Which;
        (raised.Rule, raised.Subject.Type, raised.Finding.Key).Should().Be(("RULE-FUEL-02", "fuel_dispense", "over-tank"));
        raised.Finding.Details.Should().Contain(new KeyValuePair<string, string>("litres", "106")).And.Contain(new KeyValuePair<string, string>("tank", "100")).And.Contain(new KeyValuePair<string, string>("margin", "5"));

        host.Integrity.Set("RULE-FUEL-02", enabled: true, new Dictionary<string, decimal> { ["marginPercent"] = 10m });
        var tolerated = Dispense(yard.StorageId, machine);
        tolerated["litres"] = 106m;
        (await yard.Tablet.SendAsync(RecordDispense.Name, yard.Tablet.CoSigned(tolerated, DispenseRecord.Type, "dispenseId", receiver))).Should().BeOfType<HandlerOutcome.Accepted>("10 % over is inside this company's margin");

        host.Integrity.Set("RULE-FUEL-02", enabled: false, new Dictionary<string, decimal> { ["marginPercent"] = 5m });
        var off = Dispense(yard.StorageId, machine);
        off["litres"] = 150m;
        (await yard.Tablet.SendAsync(RecordDispense.Name, yard.Tablet.CoSigned(off, DispenseRecord.Type, "dispenseId", receiver))).Should().BeOfType<HandlerOutcome.Accepted>("a switched-off rule judges nothing");
        host.Integrity.Raised.Should().ContainSingle(r => r.Rule == "RULE-FUEL-02");
        host.Integrity.Set("RULE-FUEL-02", enabled: true, new Dictionary<string, decimal> { ["marginPercent"] = 5m });
    }

    [Fact]
    public async Task A_record_that_is_not_what_the_tablets_sign_is_refused_for_good()
    {
        var yard = await FuelYard.CreateAsync(host);
        var machine = host.Assets.Add(yard.Tablet.Site, 400m);
        var receiver = Guid.CreateVersion7();
        var invalid = new HandlerOutcome.Rejected("fuel.dispense_invalid", false);
        var cases = new (string Why, Action<JsonObject> Change)[]
        {
            ("no litres", d => d["litres"] = 0),
            ("too many litres", d => d["litres"] = 50_001),
            ("a cent of a cent", d => d["litres"] = 10.001),
            ("a meter with no reading", d => d.Remove("meterReading")),
            ("a reading with no meter", d => d.Remove("meterId")),
            ("a negative totalizer", d => d["totalizerBefore"] = -1),
            ("a bad photo hash", d => d["totalizerAfterPhoto"] = "nope"),
            ("a bad meter photo", d => d["meterPhoto"] = "nope"),
            ("an extra member", d => d["receiver"] = "me"),
        };

        foreach (var (why, change) in cases)
        {
            var dispense = Dispense(yard.StorageId, machine);
            change(dispense);
            (await yard.Tablet.SendAsync(RecordDispense.Name, yard.Tablet.CoSigned(dispense, DispenseRecord.Type, "dispenseId", receiver))).Should().Be(invalid, why);
        }

        var single = yard.Tablet.Signed(Dispense(yard.StorageId, machine), DispenseRecord.Type, "dispenseId");
        (await yard.Tablet.SendAsync(RecordDispense.Name, single)).Should().Be(invalid, "one signature is not a refuel");
        var unknown = Dispense(Guid.NewGuid(), machine);
        (await yard.Tablet.SendAsync(RecordDispense.Name, yard.Tablet.CoSigned(unknown, DispenseRecord.Type, "dispenseId", receiver))).Should().Be(new HandlerOutcome.Rejected("fuel.storage_unknown", false));
        var other = yard.Tablet.CoSigned(Dispense(yard.StorageId, machine), DispenseRecord.Type, "dispenseId", receiver);
        other["coSignature"]!["envelope"]!["recordId"] = Guid.NewGuid().ToString();
        (await yard.Tablet.SendAsync(RecordDispense.Name, other)).Should().Be(new HandlerOutcome.Rejected("fuel.envelope_mismatch", false));
    }

    [Fact]
    public async Task A_tablet_gets_each_machines_latest_refuel_on_its_site_whatever_order_they_arrived_in()
    {
        var yard = await FuelYard.CreateAsync(host);
        var receiver = Guid.CreateVersion7();
        var loader = host.Assets.Add(yard.Tablet.Site, 400m);
        var truck = host.Assets.Add(yard.Tablet.Site, 400m);
        async Task Refuel(Guid machine, decimal litres, int minutesAgo, bool metered = true)
        {
            var dispense = Dispense(yard.StorageId, machine);
            dispense["litres"] = litres;
            dispense["at"] = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            if (!metered)
            {
                dispense.Remove("meterId");
                dispense.Remove("meterReading");
                dispense.Remove("meterPhoto");
            }

            await yard.Tablet.SendAsync(RecordDispense.Name, yard.Tablet.CoSigned(dispense, DispenseRecord.Type, "dispenseId", receiver));
        }

        async Task<FuelSyncTests.Pulled> Pull(Guid tenant, Guid site, DateTimeOffset? since) =>
            (await FuelSyncTests.PullAsync(host, tenant, site, since))["lastRefuels"];

        await Refuel(loader, 120m, 10);
        await Refuel(loader, 80m, 60);
        await Refuel(truck, 55.5m, 30, metered: false);

        var rows = (await Pull(yard.Tenant, yard.Tablet.Site, null)).Upserts.ToDictionary(r => r.GetProperty("id").GetGuid());

        rows.Should().HaveCount(2);
        (rows[loader].GetProperty("litres").GetString(), rows[loader].GetProperty("meterReading").GetString()).Should().Be(("120", "1234.5"), "the latest by the time of the refuel, not of its arrival");
        (rows[truck].GetProperty("litres").GetString(), rows[truck].GetProperty("meterReading").ValueKind).Should().Be(("55.5", System.Text.Json.JsonValueKind.Null));
        (await Pull(yard.Tenant, Guid.NewGuid(), null)).Upserts.Should().BeEmpty("another site's tablet");
        (await Pull(Guid.NewGuid(), yard.Tablet.Site, null)).Upserts.Should().BeEmpty("another company's tablet");

        await Task.Delay(100, TestContext.Current.CancellationToken);
        var since = DateTimeOffset.UtcNow;
        await Task.Delay(100, TestContext.Current.CancellationToken);
        (await Pull(yard.Tenant, yard.Tablet.Site, since)).Upserts.Should().BeEmpty();
        await Refuel(truck, 70m, 1);
        (await Pull(yard.Tenant, yard.Tablet.Site, since)).Upserts.Should().ContainSingle().Which.GetProperty("litres").GetString().Should().Be("70");
    }

    private static JsonObject Dispense(Guid storage, Guid machine) => new()
    {
        ["dispenseId"] = Guid.CreateVersion7().ToString(),
        ["storageId"] = storage.ToString(),
        ["assetId"] = machine.ToString(),
        ["litres"] = 120,
        ["totalizerBefore"] = 5000,
        ["totalizerAfter"] = 5120,
        ["meterId"] = Guid.CreateVersion7().ToString(),
        ["meterReading"] = 1234.5,
        ["at"] = DateTimeOffset.UtcNow.AddMinutes(-5).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
        ["totalizerBeforePhoto"] = "sha256:" + new string('1', 64),
        ["totalizerAfterPhoto"] = "sha256:" + new string('2', 64),
        ["meterPhoto"] = "sha256:" + new string('3', 64),
    };

    private static async Task<IReadOnlyList<System.Text.Json.JsonElement>> Items(FuelYard yard, string collection) =>
        [.. (await FuelYard.Json(await yard.Admin.GetAsync($"{yard.Storage}/{collection}"))).GetProperty("items").EnumerateArray()];
}
