using System.Text.Json;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Fuel.Domain;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.Fuel.Application;

/// <summary>A signed fuel record's payload; the envelope's members are read once Trust's rules are known to hold.</summary>
public sealed class SignedFuel
{
    public SignedFuel(SignedPayload payload)
    {
        Payload = payload;
    }

    public SignedPayload Payload { get; }

    public static readonly HandlerOutcome.Rejected EnvelopeMismatch = new("fuel.envelope_mismatch", Retryable: false);

    /// <summary>The envelope's ID (empty while it may still be malformed: then it matches no stored record).</summary>
    public Guid EnvelopeId =>
        Payload.Envelope.TryGetProperty("envelopeId", out var id) && Guid.TryParse(id.GetString(), out var parsed) ? parsed : Guid.Empty;

    /// <summary>The hash the envelope gives the record (Trust checked it is the record's).</summary>
    public string PayloadHash => Payload.Envelope.GetProperty("payloadHash").GetString()!;

    public Guid Signer => Guid.Parse(Payload.Envelope.GetProperty("signer").GetProperty("userId").GetString()!);

    /// <summary>Where a record came from and who signed it, for the row stored with it.</summary>
    public SignedProvenance ProvenanceOf(VerifiedCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return new()
        {
            SiteId = command.SiteId,
            SignerId = Signer,
            DeviceId = command.DeviceId,
            EnvelopeId = EnvelopeId,
            CommandId = command.CommandId,
            RecordHash = PayloadHash,
        };
    }

    /// <summary>Both envelopes of a record two people signed (ADR-0052), bound to the record; a final rejection when either is not.</summary>
    public static (SignedFuel? First, SignedFuel? Second, HandlerOutcome.Rejected? Problem) BindCo(JsonElement payload, SignedRecordKey key, HandlerOutcome.Rejected invalid)
    {
        var (signed, problem) = SignedPayloads.ReadCoSigned(payload, key);
        return problem switch
        {
            SignedPayloadProblem.None => (new SignedFuel(signed!.First), new SignedFuel(signed.Second), null),
            SignedPayloadProblem.EnvelopeMismatch => (null, null, EnvelopeMismatch),
            _ => (null, null, invalid),
        };
    }

    /// <summary>The envelope bound to the record of this type and ID (version 1); a final rejection (<paramref name="invalid"/> or a mismatch) when it is not.</summary>
    public static (SignedFuel? Signed, HandlerOutcome.Rejected? Problem) Bind(JsonElement payload, SignedRecordKey key, HandlerOutcome.Rejected invalid)
    {
        var (signed, problem) = SignedPayloads.Read(payload, key);
        return problem switch
        {
            SignedPayloadProblem.None => (new SignedFuel(signed!), null),
            SignedPayloadProblem.EnvelopeMismatch => (null, EnvelopeMismatch),
            _ => (null, invalid),
        };
    }
}
