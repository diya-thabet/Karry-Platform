using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.Testing;
using static Karry.Host.IntegrationTests.FuelPayloads;

namespace Karry.Host.IntegrationTests;

/// <summary>
/// The security review of the new fuel commands (P3.9 slice 9, ADR-0046, ADR-0052), through the real upload: what a
/// tablet cannot make the server believe (a changed record, another device's signature, an envelope for another
/// record), what a replay does, what a gap in the sequence does, and that a signed field fact is flagged, never refused.
/// </summary>
[Trait("Story", "US-P3-FUEL-03")]
public sealed class FuelSyncSecurityTests(SyncHost host) : IClassFixture<SyncHost>
{
    private sealed record Scene
    {
        public required TestTablet Tablet { get; init; }

        public required TestTablet Other { get; init; }

        public required Guid Operator { get; init; }

        public required Guid Receiver { get; init; }

        public required Guid Machine { get; init; }

        public required Guid Storage { get; init; }

        public required DateTimeOffset At { get; init; }

        public required string Admin { get; init; }
    }

    private async Task<Scene> SceneAsync(string name)
    {
        var company = await host.CompanyAsync(name);
        var storage = await StorageWithTableAsync(host, host.Admin(company), company.North);
        var tablets = (await host.TabletAsync(company), await host.TabletAsync(company));
        host.Clock.Advance(TimeSpan.FromMinutes(30));
        return new Scene
        {
            Tablet = tablets.Item1,
            Other = tablets.Item2,
            Operator = company.Operator,
            Receiver = company.Roaming,
            Machine = company.Excavator,
            Storage = storage,
            At = host.Clock.GetUtcNow().AddMinutes(-2),
            Admin = host.Admin(company),
        };
    }

    /// <summary>What the server answered for the one command: its status, its code and its flags.</summary>
    private static async Task<(string Status, string? Code, string Flags)> AnswerAsync(TestTablet tablet, JsonObject command)
    {
        var response = await tablet.SendAsync(HttpMethod.Post, "/api/v1/sync/batches", new { commands = new[] { command } });
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        var result = body.GetProperty("results")[0];
        return (result.GetProperty("status").GetString()!, result.GetProperty("code").GetString(), string.Join(",", result.GetProperty("flags").EnumerateArray().Select(f => f.GetString())));
    }

    private static JsonObject DipCommand(TestTablet tablet, long sequence, JsonObject payload) => Command(tablet, sequence, "fuel.dip.record.v1", payload);

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-024")]
    public async Task A_record_changed_after_signing_is_refused_for_good()
    {
        var scene = await SceneAsync("fuel-tamper");
        var payload = Signed(scene.Tablet, "fuel.dip", "dipId", Dip(scene.Storage, scene.At), scene.Operator);
        payload["record"]!["dipMm"] = 999;

        (await AnswerAsync(scene.Tablet, DipCommand(scene.Tablet, 1, payload))).Should().Be(("rejected", "fuel.envelope_mismatch", ""));
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-024")]
    public async Task Another_devices_signature_and_an_envelope_for_another_record_are_refused_for_good()
    {
        var scene = await SceneAsync("fuel-forged");
        var forged = Signed(scene.Tablet, "fuel.dip", "dipId", Dip(scene.Storage, scene.At), scene.Operator);
        forged["deviceSignature"] = scene.Other.SignEnvelope((JsonObject)forged["envelope"]!);
        var elsewhere = Signed(scene.Tablet, "fuel.dip", "dipId", Dip(scene.Storage, scene.At), scene.Operator);
        ((JsonObject)elsewhere["envelope"]!)["recordId"] = Guid.CreateVersion7().ToString();
        elsewhere["deviceSignature"] = scene.Tablet.SignEnvelope((JsonObject)elsewhere["envelope"]!);

        (await AnswerAsync(scene.Tablet, DipCommand(scene.Tablet, 1, forged))).Should().Be(("rejected", "trust.envelope_signature_invalid", ""));
        (await AnswerAsync(scene.Tablet, DipCommand(scene.Tablet, 2, elsewhere))).Should().Be(("rejected", "fuel.envelope_mismatch", ""));
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-025")]
    public async Task A_record_sent_again_under_a_new_command_or_with_other_content_is_refused_once_kept()
    {
        var scene = await SceneAsync("fuel-replay");
        var dip = Dip(scene.Storage, scene.At);
        var changed = (JsonObject)dip.DeepClone();
        changed["dipMm"] = 111;

        (await AnswerAsync(scene.Tablet, DipCommand(scene.Tablet, 1, Signed(scene.Tablet, "fuel.dip", "dipId", dip, scene.Operator)))).Status.Should().Be("accepted");
        (await AnswerAsync(scene.Tablet, DipCommand(scene.Tablet, 2, Signed(scene.Tablet, "fuel.dip", "dipId", (JsonObject)dip.DeepClone(), scene.Operator)))).Should().Be(("rejected", "fuel.dip_exists", ""));
        (await AnswerAsync(scene.Tablet, DipCommand(scene.Tablet, 3, Signed(scene.Tablet, "fuel.dip", "dipId", changed, scene.Operator)))).Should().Be(("rejected", "fuel.dip_exists", ""));
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-026")]
    public async Task A_gap_in_the_sequence_holds_the_command_until_the_missing_ones_arrive()
    {
        var scene = await SceneAsync("fuel-sequence");
        var late = Signed(scene.Tablet, "fuel.dip", "dipId", Dip(scene.Storage, scene.At), scene.Operator);

        (await AnswerAsync(scene.Tablet, DipCommand(scene.Tablet, 3, late))).Status.Should().Be("waiting");
        (await AnswerAsync(scene.Tablet, DipCommand(scene.Tablet, 1, Signed(scene.Tablet, "fuel.dip", "dipId", Dip(scene.Storage, scene.At), scene.Operator)))).Status.Should().Be("accepted");
        (await AnswerAsync(scene.Tablet, DipCommand(scene.Tablet, 2, Signed(scene.Tablet, "fuel.dip", "dipId", Dip(scene.Storage, scene.At), scene.Operator)))).Status.Should().Be("accepted");

        var dips = await ReadAsync(await host.SendAsync(HttpMethod.Get, $"/api/v1/fuel/storages/{scene.Storage}/dips", scene.Admin), HttpStatusCode.OK);
        dips.GetProperty("items").GetArrayLength().Should().Be(3, "the held command was applied when the gap closed");
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-011")]
    public async Task A_second_signature_must_be_for_the_same_record_and_only_a_refuel_carries_one()
    {
        var scene = await SceneAsync("fuel-cosign");
        var elsewhere = CoSigned(scene.Tablet, Dispense(scene.Storage, scene.Machine, scene.At), scene.Operator, scene.Receiver);
        var second = (JsonObject)elsewhere["coSignature"]!["envelope"]!;
        second["recordId"] = Guid.CreateVersion7().ToString();
        elsewhere["coSignature"]!["deviceSignature"] = scene.Tablet.SignEnvelope(second);
        var onADip = Signed(scene.Tablet, "fuel.dip", "dipId", Dip(scene.Storage, scene.At), scene.Operator);
        onADip["coSignature"] = CoSigned(scene.Tablet, Dispense(scene.Storage, scene.Machine, scene.At), scene.Operator, scene.Receiver)["coSignature"]!.DeepClone();

        (await AnswerAsync(scene.Tablet, Command(scene.Tablet, 1, "fuel.dispense.record.v1", elsewhere))).Should().Be(("rejected", "fuel.envelope_mismatch", ""));
        (await AnswerAsync(scene.Tablet, DipCommand(scene.Tablet, 2, onADip))).Should().Be(("rejected", "fuel.dip_invalid", ""));
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-027")]
    public async Task A_signer_who_may_not_sign_and_a_receiver_who_is_the_attendant_are_flagged_never_refused()
    {
        var scene = await SceneAsync("fuel-flagged");
        var sameperson = CoSigned(scene.Tablet, Dispense(scene.Storage, scene.Machine, scene.At), scene.Operator, scene.Operator);
        var stranger = Signed(scene.Tablet, "fuel.dip", "dipId", Dip(scene.Storage, scene.At), Guid.CreateVersion7());

        (await AnswerAsync(scene.Tablet, Command(scene.Tablet, 1, "fuel.dispense.record.v1", sameperson))).Should().Be(("conflict", null, "RECEIVER_IS_ATTENDANT"));
        (await AnswerAsync(scene.Tablet, DipCommand(scene.Tablet, 2, stranger))).Should().Be(("conflict", null, "SIGNER_NOT_ALLOWED"));
    }
}
