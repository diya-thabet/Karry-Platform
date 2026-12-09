using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.Trust.Tests;

/// <summary>A record two people sign on one tablet (ADR-0052): both envelopes bind to the same record, nothing else travels.</summary>
[Trait("Story", "US-P3-FUEL-03")]
public sealed class CoSignedPayloadsTests
{
    private static readonly Guid RecordId = Guid.Parse("018f0000-0000-7000-8000-000000000001");

    private static readonly SignedRecordKey Key = new("fuel.dispense", RecordId, 1);

    [Fact]
    public void A_payload_with_two_envelopes_on_one_record_reads_as_co_signed()
    {
        var (signed, problem) = SignedPayloads.ReadCoSigned(E(Payload()), Key);

        problem.Should().Be(SignedPayloadProblem.None);
        signed!.First.Envelope.GetProperty("signer").GetProperty("userId").GetString().Should().Be("attendant");
        signed.Second.Envelope.GetProperty("signer").GetProperty("userId").GetString().Should().Be("receiver");
        signed.Record.GetProperty("litres").GetInt32().Should().Be(50);
    }

    [Fact]
    public void A_command_that_is_not_co_signed_refuses_a_second_signature_and_a_co_signed_one_needs_it()
    {
        SignedPayloads.Read(E(Payload()), Key).Problem.Should().Be(SignedPayloadProblem.Shape, "nothing unread travels");
        var single = Payload();
        single.Remove("coSignature");
        SignedPayloads.ReadCoSigned(E(single), Key).Problem.Should().Be(SignedPayloadProblem.Shape);
        SignedPayloads.Read(E(single), Key).Problem.Should().Be(SignedPayloadProblem.None);
    }

    [Fact]
    public void The_second_signature_is_exactly_an_envelope_and_a_device_signature()
    {
        var extra = Payload();
        extra["coSignature"]!["note"] = "x";
        var noSignature = Payload();
        noSignature["coSignature"]!.AsObject().Remove("deviceSignature");
        var notAnObject = Payload();
        notAnObject["coSignature"] = "x";

        foreach (var payload in new[] { extra, noSignature, notAnObject })
        {
            SignedPayloads.ReadCoSigned(E(payload), Key).Problem.Should().Be(SignedPayloadProblem.Shape);
        }
    }

    [Fact]
    public void Either_envelope_naming_another_record_or_another_hash_is_a_mismatch()
    {
        var firstElsewhere = Payload();
        firstElsewhere["envelope"]!["recordId"] = Guid.NewGuid().ToString();
        var secondElsewhere = Payload();
        secondElsewhere["coSignature"]!["envelope"]!["recordId"] = Guid.NewGuid().ToString();
        var secondOtherHash = Payload();
        secondOtherHash["coSignature"]!["envelope"]!["payloadHash"] = "sha256:" + new string('0', 64);

        foreach (var payload in new[] { firstElsewhere, secondElsewhere, secondOtherHash })
        {
            SignedPayloads.ReadCoSigned(E(payload), Key).Problem.Should().Be(SignedPayloadProblem.EnvelopeMismatch);
        }
    }

    private static JsonElement E(JsonObject payload) => JsonDocument.Parse(payload.ToJsonString()).RootElement.Clone();

    private static JsonObject Envelope(string signer, string hash) => new()
    {
        ["v"] = 1,
        ["envelopeId"] = Guid.NewGuid().ToString(),
        ["recordType"] = Key.Type,
        ["recordId"] = RecordId.ToString(),
        ["recordVersion"] = 1,
        ["payloadHash"] = hash,
        ["signer"] = new JsonObject { ["userId"] = signer },
    };

    /// <summary>The attendant's record and envelope, with the receiver's envelope beside it, as the tablet sends them.</summary>
    private static JsonObject Payload()
    {
        var record = new JsonObject { ["dispenseId"] = RecordId.ToString(), ["litres"] = 50 };
        using var document = JsonDocument.Parse(record.ToJsonString());
        var hash = SignatureEnvelopes.PayloadHash(document.RootElement);
        return new JsonObject
        {
            ["record"] = record,
            ["envelope"] = Envelope("attendant", hash),
            ["deviceSignature"] = "sig-1",
            ["coSignature"] = new JsonObject { ["envelope"] = Envelope("receiver", hash), ["deviceSignature"] = "sig-2" },
        };
    }
}
