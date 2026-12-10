using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Fuel.Application;

namespace Karry.Modules.Fuel.Tests;

/// <summary>
/// A fuel delivery signed on a tablet (US-P3-FUEL-02 AC1, ADR-0046): the supplier's note, and the dips before and after
/// read in litres by the table in force. Kept whatever is off, with flags; the note against the dips is P3.10's rule.
/// </summary>
[Trait("Story", "US-P3-FUEL-02")]
public sealed class DeliveryCommandTests(FuelHost host) : IClassFixture<FuelHost>
{
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-020")]
    public async Task A_signed_delivery_keeps_the_note_and_the_litres_the_dips_measured_and_sent_again_stores_nothing_new()
    {
        var yard = await FuelYard.CreateAsync(host);
        (await yard.Admin.PostAsync($"{yard.Storage}/calibrations", new { effectiveFrom = Today.AddDays(-2), csv = "0;0\n100;10000" })).EnsureSuccessStatusCode();
        var delivery = Delivery(yard.StorageId);
        var payload = yard.Tablet.Signed(delivery, DeliveryRecord.Type, "deliveryId");

        var outcome = await yard.Tablet.SendAsync(RecordDelivery.Name, payload);

        var id = Guid.Parse(delivery["deliveryId"]!.GetValue<string>());
        outcome.Should().Be(new HandlerOutcome.Accepted(id));
        var stored = (await Items(await yard.Admin.GetAsync($"{yard.Storage}/deliveries"))).Single();
        (stored.GetProperty("supplier").GetString(), stored.GetProperty("noteNumber").GetString()).Should().Be(("Agil", "BL-2041"));
        (stored.GetProperty("orderedLitres").GetDecimal(), stored.GetProperty("deliveredLitres").GetDecimal(), stored.GetProperty("measuredLitres").GetDecimal()).Should().Be((5000m, 4800m, 4790m));
        stored.GetProperty("flags").GetArrayLength().Should().Be(0);

        (await yard.Tablet.SendAsync(RecordDelivery.Name, payload)).Should().Be(new HandlerOutcome.Accepted(id));
        (await yard.Tablet.SendAsync(RecordDelivery.Name, yard.Tablet.Signed(delivery, DeliveryRecord.Type, "deliveryId"))).Should().Be(new HandlerOutcome.Rejected("fuel.delivery_exists", false));
        (await Items(await yard.Admin.GetAsync($"{yard.Storage}/deliveries"))).Should().ContainSingle();
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-013")]
    public async Task A_delivery_whose_dips_disagree_with_the_note_beyond_the_tolerance_raises_RULE_FUEL_01()
    {
        var yard = await FuelYard.CreateAsync(host);
        (await yard.Admin.PostAsync($"{yard.Storage}/calibrations", new { effectiveFrom = Today.AddDays(-2), csv = "0;0\n100;10000" })).EnsureSuccessStatusCode();

        // The note says 4 800 L, 1 % is 48 L: dips of 100 mm and 575 mm measure 4 750 L (50 L off), 576 mm measures 4 760 L (40 L off).
        var off = Delivery(yard.StorageId);
        off["dipAfterMm"] = 575;
        var near = Delivery(yard.StorageId);
        near["dipAfterMm"] = 576;

        (await yard.Tablet.SendAsync(RecordDelivery.Name, yard.Tablet.Signed(near, DeliveryRecord.Type, "deliveryId"))).Should().BeOfType<HandlerOutcome.Accepted>("40 L of 4 800 L is inside 1 %");
        var mine = new HashSet<Guid>();
        mine.Add(Guid.Parse(near["deliveryId"]!.GetValue<string>()));
        host.Integrity.Raised.Should().NotContain(r => r.Rule == "RULE-FUEL-01" && mine.Contains(r.Subject.Id));
        var outcome = await yard.Tablet.SendAsync(RecordDelivery.Name, yard.Tablet.Signed(off, DeliveryRecord.Type, "deliveryId"));

        outcome.Should().BeOfType<HandlerOutcome.Conflict>().Which.Flags.Should().Equal("DELIVERY_VARIANCE");
        mine.Add(Guid.Parse(off["deliveryId"]!.GetValue<string>()));
        var raised = host.Integrity.Raised.Where(r => r.Rule == "RULE-FUEL-01" && mine.Contains(r.Subject.Id)).Should().ContainSingle().Which;
        (raised.Subject.Type, raised.Subject.Id, raised.Finding.Key).Should().Be(("fuel_delivery", Guid.Parse(off["deliveryId"]!.GetValue<string>()), "variance"));
        raised.Finding.Details.Should().Contain(new KeyValuePair<string, string>("delivered", "4800")).And.Contain(new KeyValuePair<string, string>("measured", "4750"))
            .And.Contain(new KeyValuePair<string, string>("percent", "1.042")).And.Contain(new KeyValuePair<string, string>("tolerance", "1"));

        host.Integrity.Set("RULE-FUEL-01", enabled: true, new Dictionary<string, decimal> { ["variancePercent"] = 5m });
        var wide = Delivery(yard.StorageId);
        wide["dipAfterMm"] = 575;
        mine.Add(Guid.Parse(wide["deliveryId"]!.GetValue<string>()));
        (await yard.Tablet.SendAsync(RecordDelivery.Name, yard.Tablet.Signed(wide, DeliveryRecord.Type, "deliveryId"))).Should().BeOfType<HandlerOutcome.Accepted>("1.04 % is inside this company's 5 %");

        host.Integrity.Set("RULE-FUEL-01", enabled: false, new Dictionary<string, decimal> { ["variancePercent"] = 1m });
        var off2 = Delivery(yard.StorageId);
        off2["dipAfterMm"] = 575;
        mine.Add(Guid.Parse(off2["deliveryId"]!.GetValue<string>()));
        (await yard.Tablet.SendAsync(RecordDelivery.Name, yard.Tablet.Signed(off2, DeliveryRecord.Type, "deliveryId"))).Should().BeOfType<HandlerOutcome.Accepted>("a switched-off rule judges nothing");
        host.Integrity.Set("RULE-FUEL-01", enabled: true, new Dictionary<string, decimal> { ["variancePercent"] = 1m });
        host.Integrity.Raised.Count(r => r.Rule == "RULE-FUEL-01" && mine.Contains(r.Subject.Id)).Should().Be(1);
    }

    [Fact]
    public async Task A_delivery_with_something_off_is_stored_with_its_flags_never_refused()
    {
        var yard = await FuelYard.CreateAsync(host);
        (await yard.Tablet.SendAsync(RecordDelivery.Name, yard.Tablet.Signed(Delivery(yard.StorageId), DeliveryRecord.Type, "deliveryId"))).Should().BeOfType<HandlerOutcome.Conflict>();

        (await yard.Admin.PostAsync($"{yard.Storage}/calibrations", new { effectiveFrom = Today.AddDays(-2), csv = "0;0\n100;1000" })).EnsureSuccessStatusCode();
        var tooHigh = Delivery(yard.StorageId);
        tooHigh["dipAfterMm"] = 1500;
        (await yard.Tablet.SendAsync(RecordDelivery.Name, yard.Tablet.Signed(tooHigh, DeliveryRecord.Type, "deliveryId"))).Should().BeOfType<HandlerOutcome.Conflict>();

        var elsewhere = host.Tablet(yard.Tenant, await FuelYard.SiteAsync(yard.Admin));
        (await elsewhere.SendAsync(RecordDelivery.Name, elsewhere.Signed(Delivery(yard.StorageId), DeliveryRecord.Type, "deliveryId"))).Should().BeOfType<HandlerOutcome.Conflict>();

        var kept = await Items(await yard.Admin.GetAsync($"{yard.Storage}/deliveries"));
        kept.Select(d => string.Join(' ', d.GetProperty("flags").EnumerateArray().Select(f => f.GetString()))).Should().BeEquivalentTo(
            ["NO_CALIBRATION DELIVERY_NOT_MEASURABLE", "DIP_OUT_OF_RANGE DELIVERY_NOT_MEASURABLE", "STORAGE_NOT_ON_SITE DELIVERY_VARIANCE"]);
        kept.Count(d => d.GetProperty("measuredLitres").ValueKind == JsonValueKind.Null).Should().Be(2);
    }

    [Fact]
    public async Task A_record_that_is_not_what_the_tablet_signs_is_refused_for_good()
    {
        var yard = await FuelYard.CreateAsync(host);
        var invalid = new HandlerOutcome.Rejected("fuel.delivery_invalid", false);
        var cases = new (string Why, Action<JsonObject> Change)[]
        {
            ("litres of a dip", d => d["litresBefore"] = 10),
            ("no supplier", d => d["supplier"] = "  "),
            ("a long note number", d => d["noteNumber"] = new string('9', 41)),
            ("nothing delivered", d => d["deliveredLitres"] = 0),
            ("cents of a cent", d => d["deliveredLitres"] = 10.001),
            ("too many litres", d => d["deliveredLitres"] = 1_000_001),
            ("a dip too long", d => d["dipAfterMm"] = 20_001),
            ("a cold fuel", d => d["temperatureC"] = -31),
            ("a bad photo hash", d => d["notePhoto"] = "nope"),
            ("a bad meter photo hash", d => d["meterPhoto"] = "nope"),
        };

        foreach (var (why, change) in cases)
        {
            var delivery = Delivery(yard.StorageId);
            change(delivery);
            (await yard.Tablet.SendAsync(RecordDelivery.Name, yard.Tablet.Signed(delivery, DeliveryRecord.Type, "deliveryId"))).Should().Be(invalid, why);
        }

        var unknown = Delivery(Guid.NewGuid());
        (await yard.Tablet.SendAsync(RecordDelivery.Name, yard.Tablet.Signed(unknown, DeliveryRecord.Type, "deliveryId"))).Should().Be(new HandlerOutcome.Rejected("fuel.storage_unknown", false));
        var other = yard.Tablet.Signed(Delivery(yard.StorageId), DeliveryRecord.Type, "deliveryId");
        other["envelope"]!["recordId"] = Guid.NewGuid().ToString();
        (await yard.Tablet.SendAsync(RecordDelivery.Name, other)).Should().Be(new HandlerOutcome.Rejected("fuel.envelope_mismatch", false));
    }

    private static JsonObject Delivery(Guid storage) => new()
    {
        ["deliveryId"] = Guid.CreateVersion7().ToString(),
        ["storageId"] = storage.ToString(),
        ["supplier"] = "Agil",
        ["noteNumber"] = "BL-2041",
        ["orderedLitres"] = 5000,
        ["deliveredLitres"] = 4800,
        ["dipBeforeMm"] = 100,
        ["dipAfterMm"] = 579,
        ["temperatureC"] = 18.5,
        ["at"] = DateTimeOffset.UtcNow.AddMinutes(-5).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
        ["notePhoto"] = "sha256:" + new string('d', 64),
        ["meterPhoto"] = "sha256:" + new string('e', 64),
    };

    private static async Task<IReadOnlyList<JsonElement>> Items(HttpResponseMessage response) =>
        [.. (await FuelYard.Json(response)).GetProperty("items").EnumerateArray()];
}
