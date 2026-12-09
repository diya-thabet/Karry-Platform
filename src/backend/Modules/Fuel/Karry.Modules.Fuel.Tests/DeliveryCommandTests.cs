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
    [Trait("TestCase", "TC-P3-FUEL-011")]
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
            ["NO_CALIBRATION DELIVERY_NOT_MEASURABLE", "DIP_OUT_OF_RANGE DELIVERY_NOT_MEASURABLE", "STORAGE_NOT_ON_SITE"]);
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
