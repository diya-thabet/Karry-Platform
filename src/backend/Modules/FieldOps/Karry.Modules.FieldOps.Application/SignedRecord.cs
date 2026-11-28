using System.Globalization;
using System.Text.Json;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.FieldOps.Domain;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.FieldOps.Application;

/// <summary>
/// A signed record as a command carries it (ADR-0034 §5): <c>{record, envelope, deviceSignature}</c>, where the
/// envelope names this record and its version and holds the hash of the record's RFC 8785 form.
/// </summary>
public sealed record SignedRecord(JsonElement Record, JsonElement Envelope, string DeviceSignature)
{
    public static readonly HandlerOutcome.Rejected Invalid = new("fieldops.entry_invalid", Retryable: false);

    public static readonly HandlerOutcome.Rejected EnvelopeMismatch = new("fieldops.envelope_mismatch", Retryable: false);

    /// <summary>The photos' capture records the tablet signs with the command (ADR-0032 §5); kept with the command as received.</summary>
    public const string CapturesMember = "captures";

    /// <summary>
    /// The tablet's clock as it knew it when signing, <c>{"offsetMs": server − tablet}</c> (ADR-0031 §6), for the clock
    /// skew rule (RULE-FO-03). Optional: a tablet that never measured it, or an older app, sends none (offset 0).
    /// </summary>
    public const string ClockMember = "clock";

    /// <summary>
    /// The members a shift command's payload may have: the record, its envelope and the device signature, plus the
    /// evidence list the sync module checks before the handler (ADR-0032 §7), the capture records and the clock.
    /// Anything else is refused, so nothing unread travels in a signed command.
    /// </summary>
    private static readonly HashSet<string> PayloadMembers = new(["record", "envelope", "deviceSignature", "evidence", CapturesMember, ClockMember], StringComparer.Ordinal);

    /// <summary>The signed record, or a final rejection when the payload or the envelope's binding to the record is wrong.</summary>
    public static (SignedRecord? Signed, HandlerOutcome.Rejected? Problem) Read(JsonElement payload, Guid rootId, int version) =>
        Read(payload, rootId, version, ShiftEntryRules.RecordType, Invalid);

    /// <summary>The same for another record type (a checklist, ADR-0035 §3), refused with <paramref name="invalid"/> when the payload's shape is wrong.</summary>
    public static (SignedRecord? Signed, HandlerOutcome.Rejected? Problem) Read(JsonElement payload, Guid rootId, int version, string recordType, HandlerOutcome.Rejected invalid)
    {
        if (!HasShape(payload, out var record, out var envelope, out var signature))
        {
            return (null, invalid);
        }

        return BindsTo(envelope, record, recordType, rootId, version) ? (new SignedRecord(record, envelope, signature), null) : (null, EnvelopeMismatch);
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
        if (payload.ValueKind != JsonValueKind.Object || !payload.EnumerateObject().All(m => PayloadMembers.Contains(m.Name))
            || !payload.TryGetProperty("record", out record)
            || !payload.TryGetProperty("envelope", out envelope) || envelope.ValueKind != JsonValueKind.Object
            || StringMember(payload, "deviceSignature") is not { } signed)
        {
            return false;
        }

        signature = signed;
        var capturesListed = !payload.TryGetProperty(CapturesMember, out var captures) || captures.ValueKind == JsonValueKind.Array;
        return capturesListed && TryClockOffset(payload, out _);
    }

    /// <summary>The envelope names this record (type, ID and version) and holds the hash of the record's RFC 8785 form.</summary>
    private static bool BindsTo(JsonElement envelope, JsonElement record, string recordType, Guid rootId, int version) =>
        StringMember(envelope, "recordType") == recordType
        && StringMember(envelope, "recordId") == rootId.ToString()
        && envelope.TryGetProperty("recordVersion", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n == version
        && StringMember(envelope, "payloadHash") == SignatureEnvelopes.PayloadHash(record);

    private static string? StringMember(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>
    /// Records the envelope with the device's signature in the upload's transaction (Trust checks and stores it); a final
    /// rejection with Trust's code when it is refused (a revoked tablet, a bad signature, a replay).
    /// </summary>
    internal async Task<HandlerOutcome.Rejected?> RecordAsync(
        IEnvelopeRecorder envelopes, ITenantContext tenant, VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        var tenantId = tenant.Current ?? throw new InvalidOperationException("A sync command is handled in its tenant.");
        var outcome = await envelopes.RecordAsync(transaction.Connection, transaction.Transaction,
            new EnvelopeSubmission(tenantId.Value, command.DeviceId, command.CommandId, Envelope, DeviceSignature, command.ReceivedAt), cancellationToken).ConfigureAwait(false);
        return outcome is EnvelopeOutcome.Refused refused ? new HandlerOutcome.Rejected(refused.Code, Retryable: false) : null;
    }

    /// <summary>
    /// The clock offset the command reports (0 when it has no <see cref="ClockMember"/>); false when the member is there
    /// but is not exactly <c>{"offsetMs": whole number}</c> within <see cref="ClockSkew.MaxOffsetMs"/>.
    /// </summary>
    public static bool TryClockOffset(JsonElement payload, out long offsetMs)
    {
        offsetMs = 0;
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty(ClockMember, out var clock))
        {
            return true;
        }

        return clock.ValueKind == JsonValueKind.Object && clock.EnumerateObject().Count() == 1
            && clock.TryGetProperty("offsetMs", out var offset) && offset.ValueKind == JsonValueKind.Number && offset.TryGetInt64(out offsetMs)
            && Math.Abs(offsetMs) <= ClockSkew.MaxOffsetMs;
    }

    /// <summary>When the tablet's own clock says it signed (the envelope's <c>context.deviceTime</c>); read after the envelope was accepted.</summary>
    public DateTimeOffset DeviceTime =>
        DateTimeOffset.Parse(Envelope.GetProperty("context").GetProperty("deviceTime").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.None);

    /// <summary>The person who signed (the envelope's signer, the one unlocked on the tablet); read after the envelope was accepted.</summary>
    public Guid Signer => Guid.Parse(Envelope.GetProperty("signer").GetProperty("userId").GetString()!);

    public Guid EnvelopeId => Guid.Parse(Envelope.GetProperty("envelopeId").GetString()!);

    /// <summary>
    /// Where the tablet was (the envelope's <c>context.geo</c>, ADR-0033), degrees rounded to 6 decimals and accuracy
    /// up to the next whole metre; null without one. Read after the envelope was accepted (its ranges are checked there).
    /// </summary>
    public Position? Position =>
        Envelope.TryGetProperty("context", out var context) && context.TryGetProperty("geo", out var geo)
            ? new Position(
                Math.Round(geo.GetProperty("lat").GetDecimal(), 6, MidpointRounding.AwayFromZero),
                Math.Round(geo.GetProperty("lon").GetDecimal(), 6, MidpointRounding.AwayFromZero),
                (int)Math.Ceiling(geo.GetProperty("acc").GetDecimal()))
            : null;
}
