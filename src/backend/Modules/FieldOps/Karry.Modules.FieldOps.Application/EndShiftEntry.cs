using System.Text.Json;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.FieldOps.Domain;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Trust.Contracts;
using Karry.Modules.Verification.Contracts;

namespace Karry.Modules.FieldOps.Application;

/// <summary>
/// <c>fieldops.shift_entry.end.v1</c> (US-P2-FO-04): the operator ends the segment. Stored as the next version, the
/// whole entry with the end added; Δ and the end's time are checked and flagged (RULE-FO-02, ADR-0034 §6).
/// </summary>
public sealed class EndShiftEntry(
    IShiftEntryStore store, IEnvelopeRecorder envelopes, IMeterEvents meterEvents, IIntegrityFlags integrity, ISiteGeofence geofence, ITenantContext tenant,
    IFieldSigners signers, IReviewIntake reviews)
    : ISyncCommandHandler
{
    public const string Name = "fieldops.shift_entry.end.v1";

    /// <summary>The start is not here yet (it may be in a later upload): retried later.</summary>
    public static readonly HandlerOutcome.Rejected EntryUnknown = new("fieldops.entry_unknown", Retryable: true);

    /// <summary>The entry is already ended, or the version is not the next one.</summary>
    public static readonly HandlerOutcome.Rejected VersionConflict = new("fieldops.version_conflict", Retryable: false);

    private static readonly HashSet<string> Required = ["rootId", "version", "endedAt", "endValue", "fuelEndPercent", "endPhoto"];

    private static readonly HashSet<string> Optional = ["stoppages", "remarks"];

    public string Type => Name;

    /// <summary>The end record when it has exactly the shape of ADR-0034 §5, else null (shared vectors, TC-P2-FO-012).</summary>
    public static EndRecord? ReadRecord(JsonElement record)
    {
        if (!RecordFields.HasOnly(record, Required, Optional)
            || !RecordFields.Uuid(record, "rootId", out var rootId) || !RecordFields.WholeNumber(record, "version", 2, int.MaxValue, out var version)
            || !RecordFields.Instant(record, "endedAt", out var endedAt) || !RecordFields.MeterValue(record, "endValue", out var endValue)
            || !RecordFields.WholeNumber(record, "fuelEndPercent", 0, 100, out var fuel) || !RecordFields.ContentHash(record, "endPhoto", out var photo)
            || !RecordFields.OptionalText(record, "remarks", ShiftEntryRules.MaxRemarks, out var remarks)
            || !Stoppages(record, out var stoppages))
        {
            return null;
        }

        return new EndRecord(rootId, version, endedAt, endValue, fuel, photo, remarks, stoppages);
    }

    public async Task<HandlerOutcome> HandleAsync(VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(transaction);
        if (!command.Payload.TryGetProperty("record", out var json) || ReadRecord(json) is not { } record)
        {
            return SignedRecord.Invalid;
        }

        var (rootId, version, endedAt, endValue, fuel, photo, remarks, stoppages) = record;
        var (signed, problem) = SignedRecord.Read(command.Payload, rootId, version);
        if (signed is null)
        {
            return problem!;
        }

        await store.JoinAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (await store.LatestAsync(rootId, cancellationToken).ConfigureAwait(false) is not { } start)
        {
            return EntryUnknown;
        }

        if (start.Status != ShiftEntryStatus.Open || version != start.Version + 1)
        {
            return VersionConflict;
        }

        if (await signed.RecordAsync(envelopes, tenant, command, transaction, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        // A version carries the entry's flags as of that version: the start's, then what the end raises (ADR-0034 §6).
        var raised = new List<string>(ShiftEntryRules.EndFlags(start.MeterKind, start.StartedAt, start.StartValue, endedAt, endValue));
        if (await StartShiftEntry.OverlapsAsync(store, start.OperatorId, rootId, start.StartedAt, endedAt, cancellationToken).ConfigureAwait(false))
        {
            raised.Add(ShiftEntryFlags.Overlap);
        }

        var ended = Ended(start, record, signed, command, [.. start.Flags.Union(raised, StringComparer.Ordinal)]);
        store.Add(ended);
        await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        await FindingsAsync(start, ended, signed, command, transaction, cancellationToken).ConfigureAwait(false);

        // The ended version is what a controller decides on (ADR-0037 §1): submitted in this transaction, bound to the
        // hash the operator signed.
        await reviews.SubmitAsync(transaction.Connection, transaction.Transaction, new ReviewSubmission(
            ReviewRecordTypes.ShiftEntry, rootId, ended.Version, signed.Envelope.GetProperty("payloadHash").GetString()!, ended.SiteId, ended.OperatorId,
            ended.AssetId, ended.StartedAt, ended.EndedAt, ended.Flags), cancellationToken).ConfigureAwait(false);
        return raised.Count == 0 ? new HandlerOutcome.Accepted(rootId) : new HandlerOutcome.Conflict(rootId, raised);
    }

    /// <summary>The next version: the start as it was, closed with the end the operator signed and the flags as of now.</summary>
    private static ShiftEntryVersion Ended(ShiftEntryVersion start, EndRecord end, SignedRecord signed, VerifiedCommand command, List<string> flags) => new()
    {
        TenantId = start.TenantId,
        RootId = start.RootId,
        Version = end.Version,
        Status = ShiftEntryStatus.Closed,
        SiteId = start.SiteId,
        AssetId = start.AssetId,
        MeterId = start.MeterId,
        MeterKind = start.MeterKind,
        OperatorId = start.OperatorId,
        SegmentNo = start.SegmentNo,
        PreviousRootId = start.PreviousRootId,
        ShiftDate = start.ShiftDate,
        ShiftCode = start.ShiftCode,
        ShiftStartsAt = start.ShiftStartsAt,
        ShiftEndsAt = start.ShiftEndsAt,
        StartedAt = start.StartedAt,
        StartValue = start.StartValue,
        StartPosition = start.StartPosition,
        FuelStartPercent = start.FuelStartPercent,
        StartPhoto = start.StartPhoto,
        EndedAt = end.EndedAt,
        EndValue = end.EndValue,
        EndPosition = signed.Position,
        FuelEndPercent = end.FuelPercent,
        EndPhoto = end.Photo,
        Stoppages = end.Stoppages,
        Remarks = end.Remarks ?? start.Remarks,
        Estimated = start.Estimated,
        Flags = flags,
        EnvelopeId = signed.EnvelopeId,
        CommandId = command.CommandId,
        DeviceId = command.DeviceId,
        ReceivedAt = command.ReceivedAt,
    };

    /// <summary>
    /// The integrity rules a saved end feeds, in the upload's transaction: continuity, photo, clock, geofence, signer, Δ
    /// against the shift; and a "missing end" raised meanwhile no longer holds (ADR-0038 §5).
    /// </summary>
    private async Task FindingsAsync(
        ShiftEntryVersion start, ShiftEntryVersion ended, SignedRecord signed, VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        var (rootId, siteId) = (ended.RootId, start.SiteId); // the end photo was just set from the signed end
        await IntegrityFindings.SyncContinuityAsync(store, meterEvents, integrity, transaction, start.MeterId, start.MeterKind, siteId, cancellationToken).ConfigureAwait(false);
        await IntegrityFindings.SyncPhotoAsync(store, integrity, transaction, command.Payload, signed.EnvelopeId, rootId, "end", ended.EndPhoto!, start.StartPhoto, siteId, cancellationToken)
            .ConfigureAwait(false);
        await IntegrityFindings.SyncClockAsync(integrity, transaction, signed, StartShiftEntry.ClockOffset(command), command.ReceivedAt, rootId, "end", siteId, cancellationToken)
            .ConfigureAwait(false);
        await IntegrityFindings.SyncGeofenceAsync(geofence, integrity, transaction, signed, rootId, "end", siteId, cancellationToken).ConfigureAwait(false);
        await IntegrityFindings.SyncSignerAsync(signers, integrity, transaction, signed, rootId, "end", siteId, cancellationToken).ConfigureAwait(false);
        var subject = new FlagSubject(IntegrityFindings.ShiftEntry, rootId);
        var tolerance = (await integrity.SettingsAsync(IntegrityRules.Delta, cancellationToken).ConfigureAwait(false)).Thresholds["toleranceHours"];
        await integrity.SyncAsync(transaction.Connection, transaction.Transaction, subject, IntegrityRules.Delta, siteId, IntegrityFindings.Delta(ended, tolerance), cancellationToken)
            .ConfigureAwait(false);
        await integrity.SyncAsync(transaction.Connection, transaction.Transaction, subject, IntegrityRules.MissingEnd, siteId, [], cancellationToken).ConfigureAwait(false);
    }

    private static bool Stoppages(JsonElement record, out IReadOnlyList<Stoppage> stoppages)
    {
        stoppages = [];
        if (!record.TryGetProperty("stoppages", out var list))
        {
            return true;
        }

        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > ShiftEntryRules.MaxStoppages)
        {
            return false;
        }

        var read = new List<Stoppage>();
        foreach (var item in list.EnumerateArray())
        {
            if (!RecordFields.HasOnly(item, new HashSet<string> { "reason", "minutes" }, new HashSet<string>())
                || item.GetProperty("reason").ValueKind != JsonValueKind.String || !ShiftEntryRules.StoppageReasons.Contains(item.GetProperty("reason").GetString()!)
                || !RecordFields.WholeNumber(item, "minutes", 1, 24 * 60, out var minutes))
            {
                return false;
            }

            read.Add(new Stoppage(item.GetProperty("reason").GetString()!, minutes));
        }

        stoppages = read;
        return true;
    }
}
