using System.Text.Json;

namespace Karry.Modules.Trust.Contracts;

/// <summary>What a signed command's envelope must name: the record's type, ID and version.</summary>
public readonly record struct SignedRecordKey(string Type, Guid Id, int Version);

/// <summary>A signed record as a command carries it: the record, its envelope v1 and the device's signature.</summary>
public sealed record SignedPayload(JsonElement Record, JsonElement Envelope, string DeviceSignature);

/// <summary>
/// A record signed by two people on one tablet (ADR-0052): the first signer's envelope and the second's, both naming the
/// record and holding the hash of the same record. <see cref="Record"/> is the one record both signed.
/// </summary>
public sealed record CoSignedPayload(SignedPayload First, SignedPayload Second)
{
    public JsonElement Record => First.Record;
}

/// <summary>Why a signed command's payload was not read: its shape, or an envelope naming another record.</summary>
public enum SignedPayloadProblem
{
    None,
    Shape,
    EnvelopeMismatch,
}

/// <summary>
/// Reading a signed command's payload strictly (ADR-0034 §5), for every module whose tablets sign records:
/// <c>{record, envelope, deviceSignature}</c>, plus the evidence list the Sync module checks (ADR-0032 §7), the capture
/// records and the clock (ADR-0031 §6). Anything else is refused, so nothing unread travels in a signed command. The
/// envelope must name the record and hold the hash of its RFC 8785 form; Trust checks the rest when it records it.
/// </summary>
public static class SignedPayloads
{
    /// <summary>The photos' capture records the tablet signs with the command (ADR-0032 §5); kept with the command as received.</summary>
    public const string CapturesMember = "captures";

    /// <summary>
    /// Whether the command's capture records, written by the app's camera, name the photo: its <c>sha256:</c> reference
    /// against a record's bare hex.
    /// </summary>
    public static bool HasCapture(JsonElement payload, string photo)
    {
        ArgumentNullException.ThrowIfNull(photo);
        if (!photo.StartsWith("sha256:", StringComparison.Ordinal) || payload.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var hex = photo["sha256:".Length..];
        return payload.TryGetProperty(CapturesMember, out var captures) && captures.ValueKind == JsonValueKind.Array
            && captures.EnumerateArray().Any(capture => NamesHash(capture, hex));
    }

    private static bool NamesHash(JsonElement capture, string hex)
    {
        if (capture.ValueKind != JsonValueKind.Object || !capture.TryGetProperty("sha256", out var sha))
        {
            return false;
        }

        return sha.ValueKind == JsonValueKind.String && string.Equals(sha.GetString(), hex, StringComparison.Ordinal);
    }

    /// <summary>The tablet's clock as it knew it when signing, <c>{"offsetMs": server − tablet}</c> (ADR-0031 §6); optional.</summary>
    public const string ClockMember = "clock";

    /// <summary>The largest offset a command may report: beyond a year it is not a clock, it is a broken value.</summary>
    public const long MaxClockOffsetMs = 366L * 24 * 60 * 60 * 1000;

    /// <summary>The second signer's <c>{envelope, deviceSignature}</c> in a co-signed command (ADR-0052); any other command refuses it.</summary>
    public const string CoSignatureMember = "coSignature";

    private static readonly HashSet<string> Members =
        new(["record", "envelope", "deviceSignature", "evidence", CapturesMember, ClockMember], StringComparer.Ordinal);

    private static readonly HashSet<string> CoSignedMembers = new([.. Members, CoSignatureMember], StringComparer.Ordinal);

    /// <summary>The signed record, or why not: the payload's shape, or an envelope bound to another record.</summary>
    public static (SignedPayload? Signed, SignedPayloadProblem Problem) Read(JsonElement payload, SignedRecordKey key)
    {
        if (Parts(payload, Members) is not { } signed)
        {
            return (null, SignedPayloadProblem.Shape);
        }

        return BindsTo(signed, key) ? (signed, SignedPayloadProblem.None) : (null, SignedPayloadProblem.EnvelopeMismatch);
    }

    /// <summary>
    /// A record two people signed (ADR-0052): the payload of <see cref="Read"/> plus <c>coSignature: {envelope, deviceSignature}</c>,
    /// both envelopes naming this record and holding its hash. The second signer's person is judged by the handler.
    /// </summary>
    public static (CoSignedPayload? Signed, SignedPayloadProblem Problem) ReadCoSigned(JsonElement payload, SignedRecordKey key)
    {
        if (Parts(payload, CoSignedMembers) is not { } first || CoSignature(payload, first.Record) is not { } second)
        {
            return (null, SignedPayloadProblem.Shape);
        }

        return BindsTo(first, key) && BindsTo(second, key) ? (new CoSignedPayload(first, second), SignedPayloadProblem.None) : (null, SignedPayloadProblem.EnvelopeMismatch);
    }

    /// <summary>The clock offset (0 without a clock member); false when the member is not exactly <c>{"offsetMs": whole number}</c> within range.</summary>
    public static bool TryClockOffset(JsonElement payload, out long offsetMs)
    {
        offsetMs = 0;
        if (!IsObject(payload) || !payload.TryGetProperty(ClockMember, out var clock))
        {
            return true;
        }

        if (!OnlyOffset(clock) || IntegerMember(clock, "offsetMs") is not { } offset)
        {
            return false;
        }

        offsetMs = offset;
        return Math.Abs(offset) <= MaxClockOffsetMs;
    }

    /// <summary>The payload's record, envelope and signature when it has exactly the allowed members, well formed.</summary>
    private static SignedPayload? Parts(JsonElement payload, IReadOnlySet<string> allowed)
    {
        if (!OnlyKnownMembers(payload, allowed) || !payload.TryGetProperty("record", out var record))
        {
            return null;
        }

        if (ObjectMember(payload, "envelope") is not { } envelope || StringMember(payload, "deviceSignature") is not { } signature)
        {
            return null;
        }

        return CapturesListed(payload) && TryClockOffset(payload, out _) ? new SignedPayload(record, envelope, signature) : null;
    }

    /// <summary>The envelope names this record (type, ID and version) and holds the hash of the record's RFC 8785 form.</summary>
    private static bool BindsTo(SignedPayload signed, SignedRecordKey key)
    {
        var envelope = signed.Envelope;
        var type = StringMember(envelope, "recordType") == key.Type;
        var id = StringMember(envelope, "recordId") == key.Id.ToString();
        var version = IntegerMember(envelope, "recordVersion") == key.Version;
        var hash = StringMember(envelope, "payloadHash") == SignatureEnvelopes.PayloadHash(signed.Record);
        return new[] { type, id, version, hash }.All(holds => holds);
    }

    private static bool IsObject(JsonElement element) => element.ValueKind == JsonValueKind.Object;

    private static bool OnlyOffset(JsonElement clock) => IsObject(clock) && clock.EnumerateObject().Count() == 1;

    private static bool OnlyKnownMembers(JsonElement payload, IReadOnlySet<string> allowed) => IsObject(payload) && payload.EnumerateObject().All(m => allowed.Contains(m.Name));

    /// <summary>The second signer's envelope and signature on the same record, when <c>coSignature</c> has exactly those two members.</summary>
    private static SignedPayload? CoSignature(JsonElement payload, JsonElement record)
    {
        if (ObjectMember(payload, CoSignatureMember) is not { } co || co.EnumerateObject().Count() != 2)
        {
            return null;
        }

        return ObjectMember(co, "envelope") is { } envelope && StringMember(co, "deviceSignature") is { } signature ? new SignedPayload(record, envelope, signature) : null;
    }

    private static bool CapturesListed(JsonElement payload) =>
        !payload.TryGetProperty(CapturesMember, out var captures) || captures.ValueKind == JsonValueKind.Array;

    private static JsonElement? ObjectMember(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && IsObject(value) ? value : null;

    private static string? StringMember(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? IntegerMember(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        return value.TryGetInt64(out var number) ? number : null;
    }
}
