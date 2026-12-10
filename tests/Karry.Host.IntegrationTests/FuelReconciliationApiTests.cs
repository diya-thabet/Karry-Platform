using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.Testing;
using static Karry.Host.IntegrationTests.FuelPayloads;

namespace Karry.Host.IntegrationTests;

/// <summary>
/// A storage's reconciliation through the real stack (US-P3-FUEL-04 AC2, ADR-0046 §3, TC-P3-FUEL-002): the opening dip,
/// what came in and went out after it, the closing dip, and a verdict that needs more than the tolerance and more than
/// the dipstick can tell. Late data changes the answer on the next read, with nothing to recompute.
/// </summary>
[Trait("Story", "US-P3-FUEL-04")]
public sealed class FuelReconciliationApiTests(SyncHost host) : IClassFixture<SyncHost>
{
    private sealed record Scene
    {
        public required string Admin { get; init; }

        public required Guid Storage { get; init; }

        public required TestTablet Tablet { get; init; }

        public required Guid Operator { get; init; }

        public required Guid Receiver { get; init; }

        public required Guid Machine { get; init; }

        public required DateOnly Day { get; init; }
    }

    private async Task<Scene> SceneAsync(string name)
    {
        var company = await host.CompanyAsync(name);
        var admin = host.Admin(company);
        var storage = await StorageWithTableAsync(host, admin, company.North);
        var tablet = await host.TabletAsync(company);
        host.Clock.Advance(TimeSpan.FromDays(4));
        return new Scene
        {
            Admin = admin,
            Storage = storage,
            Tablet = tablet,
            Operator = company.Operator,
            Receiver = company.Roaming,
            Machine = company.Excavator,
            Day = DateOnly.FromDateTime(host.Clock.GetUtcNow().UtcDateTime.AddDays(-3)),
        };
    }

    private static DateTimeOffset At(DateOnly day, int hour) => new(day.ToDateTime(new TimeOnly(hour, 0)), TimeSpan.Zero);

    private static JsonObject DipAt(Guid storage, DateTimeOffset at, int mm)
    {
        var dip = Dip(storage, at);
        dip["dipMm"] = mm;
        return dip;
    }

    private static JsonObject DeliveryOf(Guid storage, DateTimeOffset at, int litres)
    {
        var delivery = Delivery(storage, at);
        delivery["deliveredLitres"] = litres;
        return delivery;
    }

    private static async Task SendAsync(Scene scene, params (string Type, JsonObject Payload)[] commands)
    {
        var sequence = 0;
        var batch = commands.Select(c => Command(scene.Tablet, ++sequence, c.Type + ".record.v1", c.Payload)).ToArray();
        var response = await scene.Tablet.SendAsync(HttpMethod.Post, "/api/v1/sync/batches", new { commands = batch });
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("status").GetString()).Should().OnlyContain(s => s == "accepted" || s == "conflict", body.ToString());
    }

    private static (string Type, JsonObject Payload) DipCommandAt(Scene scene, DateTimeOffset at, int mm) =>
        ("fuel.dip", Signed(scene.Tablet, "fuel.dip", "dipId", DipAt(scene.Storage, at, mm), scene.Operator));

    private async Task<JsonElement> ReadAsync(Scene scene, string query, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await host.SendAsync(HttpMethod.Get, $"/api/v1/fuel/storages/{scene.Storage}/reconciliation?{query}", scene.Admin);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(expected, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-002")]
    public async Task A_day_reconciles_from_the_last_dip_before_it_to_the_last_dip_in_it_and_late_data_changes_the_verdict()
    {
        var scene = await SceneAsync("fuel-recon");
        var (day, storage) = (scene.Day, scene.Storage);
        // 100 L a centimetre: 800 mm = 8 000 L. In 1 000 L, out 120 + 40 L: 8 840 L expected, 8 790 L found = 50 L unexplained.
        var refuel = CoSigned(scene.Tablet, Dispense(storage, scene.Machine, At(day, 10)), scene.Operator, scene.Receiver);
        await SendAsync(
            scene,
            DipCommandAt(scene, At(day.AddDays(-1), 12), 800),
            ("fuel.delivery", Signed(scene.Tablet, "fuel.delivery", "deliveryId", DeliveryOf(storage, At(day, 9), 1_000), scene.Operator)),
            ("fuel.dispense", refuel),
            ("fuel.other_use", Signed(scene.Tablet, "fuel.other_use", "otherUseId", OtherUse(storage, At(day, 11)), scene.Operator)),
            DipCommandAt(scene, At(day, 18), 879));

        var first = await ReadAsync(scene, $"from={day:yyyy-MM-dd}");

        first.GetProperty("status").GetString().Should().Be("reconciled");
        first.GetProperty("opening").GetProperty("litres").GetDecimal().Should().Be(8_000m);
        first.GetProperty("closing").GetProperty("litres").GetDecimal().Should().Be(8_790m);
        var moved = first.GetProperty("movements");
        (moved.GetProperty("delivered").GetDecimal(), moved.GetProperty("refuelled").GetDecimal(), moved.GetProperty("otherUses").GetDecimal()).Should().Be((1_000m, 120m, 40m));
        first.GetProperty("dipUncertainty").GetDecimal().Should().Be(20m, "one 0.1 cm step is 10 L at each end");
        var result = first.GetProperty("result");
        result.GetProperty("variance").GetDecimal().Should().Be(50m);
        result.GetProperty("baseLitres").GetDecimal().Should().Be(160m);
        result.GetProperty("exceeds").GetBoolean().Should().BeTrue("50 L is beyond 0.5 % of 160 L and beyond the dipstick's 20 L");

        // A later dip the same day, read 10 L lower than expected: now within what the dipstick can tell apart.
        await SendLateAsync(scene, DipAt(storage, At(day, 19), 883));
        var later = await ReadAsync(scene, $"from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}");

        later.GetProperty("closing").GetProperty("litres").GetDecimal().Should().Be(8_830m);
        later.GetProperty("result").GetProperty("variance").GetDecimal().Should().Be(10m);
        later.GetProperty("result").GetProperty("exceeds").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task A_period_with_nothing_measured_before_or_after_says_so_and_a_bad_period_is_refused()
    {
        var scene = await SceneAsync("fuel-recon-gaps");
        var day = scene.Day;

        (await ReadAsync(scene, $"from={day:yyyy-MM-dd}")).GetProperty("status").GetString().Should().Be("no_opening");

        await SendAsync(scene, DipCommandAt(scene, At(day.AddDays(-1), 12), 800));
        (await ReadAsync(scene, $"from={day:yyyy-MM-dd}")).GetProperty("status").GetString().Should().Be("no_closing", "one measure is not two");

        await ReadAsync(scene, $"from={day:yyyy-MM-dd}&to={day.AddDays(-1):yyyy-MM-dd}", HttpStatusCode.BadRequest);
        await ReadAsync(scene, $"from={day:yyyy-MM-dd}&to={day.AddDays(40):yyyy-MM-dd}", HttpStatusCode.BadRequest);
        await ReadAsync(scene, "to=2026-01-01", HttpStatusCode.BadRequest);
    }

    private async Task<IReadOnlyList<JsonElement>> VarianceFlagsAsync(Scene scene, string status = "open")
    {
        var response = await host.SendAsync(HttpMethod.Get, $"/api/v1/integrity/flags?rule=RULE-FUEL-04&status={status}&limit=100", scene.Admin);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return [.. JsonDocument.Parse(body).RootElement.GetProperty("items").EnumerateArray().Select(i => i.Clone())];
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-004")]
    public async Task The_variance_flag_of_a_day_opens_when_the_closing_dip_arrives_and_closes_when_a_later_dip_explains_it()
    {
        var scene = await SceneAsync("fuel-recon-flag");
        var (day, storage) = (scene.Day, scene.Storage);
        var refuel = CoSigned(scene.Tablet, Dispense(storage, scene.Machine, At(day, 10)), scene.Operator, scene.Receiver);
        await SendAsync(
            scene,
            DipCommandAt(scene, At(day.AddDays(-1), 12), 800),
            ("fuel.delivery", Signed(scene.Tablet, "fuel.delivery", "deliveryId", DeliveryOf(storage, At(day, 9), 1_000), scene.Operator)),
            ("fuel.dispense", refuel),
            ("fuel.other_use", Signed(scene.Tablet, "fuel.other_use", "otherUseId", OtherUse(storage, At(day, 11)), scene.Operator)));
        (await VarianceFlagsAsync(scene)).Should().BeEmpty("no closing dip yet: nothing to judge");

        await SendLateAsync(scene, DipAt(storage, At(day, 18), 879), 5);
        var opened = await VarianceFlagsAsync(scene);

        var flag = opened.Should().ContainSingle("50 L is beyond 0.5 % of 160 L and beyond the dipstick's 20 L").Which;
        flag.GetProperty("closedAt").ValueKind.Should().Be(JsonValueKind.Null);
        flag.GetProperty("subject").GetProperty("type").GetString().Should().Be("fuel_storage_day");
        flag.GetProperty("details").GetProperty("variance").GetString().Should().Be("50");
        flag.GetProperty("details").GetProperty("storageId").GetString().Should().Be(storage.ToString("D"), "the review queue links to the storage");
        flag.GetProperty("details").GetProperty("storage").GetString().Should().NotBeNullOrEmpty();
        flag.GetProperty("details").GetProperty("uncertainty").GetString().Should().Be("20", "one 0.1 cm step is 10 L at each measure, read in the upload too");

        await SendLateAsync(scene, DipAt(storage, At(day, 19), 883), 6);
        (await VarianceFlagsAsync(scene)).Should().BeEmpty("nothing is left open");
        var closed = await VarianceFlagsAsync(scene, "closed");

        var settled = closed.Should().ContainSingle().Which;
        settled.GetProperty("closeReason").GetString().Should().Be("re-evaluated", "10 L is within what the dipstick can tell apart");
        settled.GetProperty("closedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-004")]
    public async Task A_record_older_than_a_day_without_a_dip_still_raises_and_clears_the_flag_of_the_day_it_changes()
    {
        var scene = await SceneAsync("fuel-recon-gap-day");
        var (wednesday, storage) = (scene.Day, scene.Storage);
        var monday = wednesday.AddDays(-2);
        // Dips on Monday and Wednesday evening, none on Tuesday: Wednesday opens with Monday's dip, 8 000 L in and out.
        await SendAsync(scene, DipCommandAt(scene, At(monday, 18), 800), DipCommandAt(scene, At(wednesday, 18), 800));
        (await VarianceFlagsAsync(scene)).Should().BeEmpty("nothing moved and nothing is missing");

        await SendLateAsync(scene, "fuel.delivery", "deliveryId", DeliveryOf(storage, At(monday, 20), 1_000), 3);
        var opened = await VarianceFlagsAsync(scene);

        var flag = opened.Should().ContainSingle("1 000 L delivered on Monday evening is not in Wednesday's tank").Which;
        flag.GetProperty("details").GetProperty("day").GetString().Should().Be($"{wednesday:yyyy-MM-dd}");

        var use = OtherUse(storage, At(monday, 21));
        use["litres"] = 1_000;
        await SendLateAsync(scene, "fuel.other_use", "otherUseId", use, 4);

        (await VarianceFlagsAsync(scene)).Should().BeEmpty("Monday's other use explains the 1 000 L");
        (await VarianceFlagsAsync(scene, "closed")).Should().ContainSingle().Which.GetProperty("closeReason").GetString().Should().Be("re-evaluated");
    }

    private static Task SendLateAsync(Scene scene, JsonObject dip, int sequence = 6) => SendLateAsync(scene, "fuel.dip", "dipId", dip, sequence);

    private static async Task SendLateAsync(Scene scene, string type, string idName, JsonObject record, int sequence)
    {
        var command = Command(scene.Tablet, sequence, type + ".record.v1", Signed(scene.Tablet, type, idName, record, scene.Operator));
        var response = await scene.Tablet.SendAsync(HttpMethod.Post, "/api/v1/sync/batches", new { commands = new[] { command } });
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        body.GetProperty("results")[0].GetProperty("status").GetString().Should().BeOneOf(["accepted", "conflict"], body.ToString());
    }
}
