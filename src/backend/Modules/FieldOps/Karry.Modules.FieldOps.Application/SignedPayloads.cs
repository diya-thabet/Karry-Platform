using System.Text.Json;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.FieldOps.Domain;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.FieldOps.Application;

/// <summary>Reading a signed command's payload strictly (ADR-0034 §5): its shape, its envelope's binding to the record, its clock.</summary>
internal static class SignedPayloads
{
    /// <summary>
    /// The members a signed command's payload may have: the record, its envelope and the device signature, plus the
    /// evidence list the sync module checks before the handler (ADR-0032 §7), the capture records and the clock.
    /// Anything else is refused, so nothing unread travels in a signed command.
    /// </summary>
    private static readonly HashSet<string> PayloadMembers =
        new(["record", "envelope", "deviceSignature", "evidence", SignedRecord.CapturesMember, SignedRecord.ClockMember], StringComparer.Ordinal);

    /// <summary>The signed record, refused with <paramref name="invalid"/> when the payload's shape is wrong and with a mismatch when the envelope names another record.</summary>
    public static (SignedRecord? Signed, HandlerOutcome.Rejected? Problem) Read(JsonElement payload, RecordKey key, HandlerOutcome.Rejected invalid)
    {
        if (!HasShape(payload, out var record, out var envelope, out var signature))
        {
            return (null, invalid);
        }

        return BindsTo(envelope, record, key) ? (new SignedRecord(record, envelope, signature), null) : (null, SignedRecord.EnvelopeMismatch);
    }

    /// <summary>
    /// The payload is <c>{record, envelope, deviceSignature}</c> (an object and a string for the last two), with no other
    /// member than <see cref="PayloadMembers"/>, the captures as a list and a well-formed clock.
    /// </summary>
    private static bool HasShape(JsonElement payload, out JsonElement record, out JsonElement envelope, out string signature)
    {
        record = default;
        envelope = default;
        signature = string.Empty;
        if (!OnlyKnownMembers(payload) || !payload.TryGetProperty("record", out record))
        {
            return false;
        }

        if (ObjectMember(payload, "envelope") is not { } found || StringMember(payload, "deviceSignature") is not { } signed)
        {
            return false;
        }

        (envelope, signature) = (found, signed);
        return CapturesListed(payload) && TryClockOffset(payload, out _);
    }

    /// <summary>The envelope names this record (type, ID and version) and holds the hash of the record's RFC 8785 form.</summary>
    private static bool BindsTo(JsonElement envelope, JsonElement record, RecordKey key)
    {
        var named = StringMember(envelope, "recordType") == key.Type && StringMember(envelope, "recordId") == key.Id.ToString();
        var sameVersion = IntegerMember(envelope, "recordVersion") == key.Version;
        return named && sameVersion && StringMember(envelope, "payloadHash") == SignatureEnvelopes.PayloadHash(record);
    }

    /// <summary>The clock offset (0 without a clock member); false when the member is not exactly <c>{"offsetMs": whole number}</c> within range.</summary>
    public static bool TryClockOffset(JsonElement payload, out long offsetMs)
    {
        offsetMs = 0;
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty(SignedRecord.ClockMember, out var clock))
        {
            return true;
        }

        var onlyOffset = clock.ValueKind == JsonValueKind.Object && clock.EnumerateObject().Count() == 1;
        if (!onlyOffset || IntegerMember(clock, "offsetMs") is not { } offset)
        {
            return false;
        }

        offsetMs = offset;
        return Math.Abs(offset) <= ClockSkew.MaxOffsetMs;
    }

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

    private static bool OnlyKnownMembers(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object && payload.EnumerateObject().All(m => PayloadMembers.Contains(m.Name));

    private static bool CapturesListed(JsonElement payload) =>
        !payload.TryGetProperty(SignedRecord.CapturesMember, out var captures) || captures.ValueKind == JsonValueKind.Array;

    private static JsonElement? ObjectMember(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    private static string? StringMember(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? IntegerMember(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;
}
