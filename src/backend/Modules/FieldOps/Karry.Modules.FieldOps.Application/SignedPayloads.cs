using System.Text.Json;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.FieldOps.Domain;
using Karry.Modules.Trust.Contracts;
using TrustPayloads = Karry.Modules.Trust.Contracts.SignedPayloads;

namespace Karry.Modules.FieldOps.Application;

/// <summary>Reading a signed command's payload strictly (Trust's <see cref="TrustPayloads"/>), as FieldOps' handlers reject it.</summary>
internal static class SignedPayloads
{
    /// <summary>The signed record, refused with <paramref name="invalid"/> when the payload's shape is wrong and with a mismatch when the envelope names another record.</summary>
    public static (SignedRecord? Signed, HandlerOutcome.Rejected? Problem) Read(JsonElement payload, RecordKey key, HandlerOutcome.Rejected invalid)
    {
        var (signed, problem) = TrustPayloads.Read(payload, new SignedRecordKey(key.Type, key.Id, key.Version));
        return problem switch
        {
            SignedPayloadProblem.None => (new SignedRecord(signed!.Record, signed.Envelope, signed.DeviceSignature), null),
            SignedPayloadProblem.EnvelopeMismatch => (null, SignedRecord.EnvelopeMismatch),
            _ => (null, invalid),
        };
    }

    /// <summary>The clock offset (0 without a clock member); false when the member is not exactly <c>{"offsetMs": whole number}</c> within range.</summary>
    public static bool TryClockOffset(JsonElement payload, out long offsetMs) => TrustPayloads.TryClockOffset(payload, out offsetMs);

    /// <summary>The tablet's position in the envelope's context, rounded as stored; null without one.</summary>
    public static Position? PositionOf(JsonElement envelope)
    {
        if (!envelope.TryGetProperty("context", out var context) || !context.TryGetProperty("geo", out var geo))
        {
            return null;
        }

        static decimal Degrees(JsonElement value) => Math.Round(value.GetDecimal(), 6, MidpointRounding.AwayFromZero);
        return new Position(Degrees(geo.GetProperty("lat")), Degrees(geo.GetProperty("lon")), (int)Math.Ceiling(geo.GetProperty("acc").GetDecimal()));
    }
}
