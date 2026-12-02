using System.Globalization;
using System.Text.Json;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.FieldOps.Domain;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.FieldOps.Application;

/// <summary>What a signed envelope must name: the record's type, ID and version.</summary>
public readonly record struct RecordKey(string Type, Guid Id, int Version);

/// <summary>
/// A signed record as a command carries it (ADR-0034 §5): <c>{record, envelope, deviceSignature}</c>, where the
/// envelope names this record and its version and holds the hash of the record's RFC 8785 form.
/// </summary>
public sealed record SignedRecord(JsonElement Record, JsonElement Envelope, string DeviceSignature)
{
    public static readonly HandlerOutcome.Rejected Invalid = new("fieldops.entry_invalid", Retryable: false);

    public static readonly HandlerOutcome.Rejected EnvelopeMismatch = new("fieldops.envelope_mismatch", Retryable: false);

    /// <summary>The photos' capture records the tablet signs with the command (ADR-0032 §5); kept with the command as received.</summary>
    public const string CapturesMember = Trust.Contracts.SignedPayloads.CapturesMember;

    /// <summary>
    /// The tablet's clock as it knew it when signing, <c>{"offsetMs": server − tablet}</c> (ADR-0031 §6), for the clock
    /// skew rule (RULE-FO-03). Optional: a tablet that never measured it, or an older app, sends none (offset 0).
    /// </summary>
    public const string ClockMember = Trust.Contracts.SignedPayloads.ClockMember;

    /// <summary>The signed shift entry record, or a final rejection when the payload or the envelope's binding to the record is wrong.</summary>
    public static (SignedRecord? Signed, HandlerOutcome.Rejected? Problem) Read(JsonElement payload, Guid rootId, int version) =>
        SignedPayloads.Read(payload, new RecordKey(ShiftEntryRules.RecordType, rootId, version), Invalid);

    /// <summary>
    /// The clock offset the command reports (0 when it has no <see cref="ClockMember"/>); false when the member is there
    /// but is not exactly <c>{"offsetMs": whole number}</c> within <see cref="ClockSkew.MaxOffsetMs"/>.
    /// </summary>
    public static bool TryClockOffset(JsonElement payload, out long offsetMs) => SignedPayloads.TryClockOffset(payload, out offsetMs);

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
    public Position? Position => SignedPayloads.PositionOf(Envelope);
}

/// <summary>A signed command being handled: its signed record (the evidence), the command, and the upload's transaction.</summary>
public sealed record SignedCall(SignedRecord Evidence, VerifiedCommand Command, ISyncTransaction Transaction)
{
    /// <summary>
    /// Records the envelope with the device's signature in the upload's transaction (Trust checks and stores it); a final
    /// rejection with Trust's code when it is refused (a revoked tablet, a bad signature, a replay).
    /// </summary>
    internal async Task<HandlerOutcome.Rejected?> RecordEnvelopeAsync(IEnvelopeRecorder envelopes, ITenantContext tenant, CancellationToken cancellationToken)
    {
        var tenantId = tenant.Current ?? throw new InvalidOperationException("A sync command is handled in its tenant.");
        var submission = new EnvelopeSubmission(tenantId.Value, Command.DeviceId, Command.CommandId, Evidence.Envelope, Evidence.DeviceSignature, Command.ReceivedAt);
        var outcome = await envelopes.RecordAsync(Transaction.Connection, Transaction.Transaction, submission, cancellationToken).ConfigureAwait(false);
        return outcome is EnvelopeOutcome.Refused refused ? new HandlerOutcome.Rejected(refused.Code, Retryable: false) : null;
    }
}
