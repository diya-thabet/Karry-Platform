using System.Text.Json;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Contracts;
using Karry.Modules.FieldOps.Domain;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Trust.Contracts;

namespace Karry.Modules.FieldOps.Application;

/// <summary>
/// <c>fieldops.shift_entry.start.v1</c> (US-P2-FO-01, ADR-0034): an operator starts a segment on a machine. Stored as
/// version 1 with its envelope in the upload's transaction; the shift is resolved from the site's rules at the start's
/// time; what needs a look is flagged, never refused (ADR-0031 §3).
/// </summary>
public sealed class StartShiftEntry(
    IShiftEntryStore store, IEnvelopeRecorder envelopes, IMeterDirectory meters, IMeterEvents meterEvents, IShiftCalendar shifts, IIntegrityFlags integrity, ITenantContext tenant, ISiteGeofence geofence, IFieldSigners signers,
    IAssetDirectory assets)
    : ISyncCommandHandler
{
    public const string Name = "fieldops.shift_entry.start.v1";

    public static readonly HandlerOutcome.Rejected MeterUnknown = new("fieldops.meter_unknown", Retryable: false);

    public static readonly HandlerOutcome.Rejected EntryExists = new("fieldops.entry_exists", Retryable: false);

    /// <summary>The previous segment of a handover is not here yet (another tablet's upload): retried later.</summary>
    public static readonly HandlerOutcome.Rejected PreviousUnknown = new("fieldops.previous_unknown", Retryable: true);

    private static readonly HashSet<string> Required = ["rootId", "version", "assetId", "meterId", "startedAt", "startValue", "fuelStartPercent", "startPhoto"];

    private static readonly HashSet<string> Optional = ["previousRootId", "remarks"];

    public string Type => Name;

    /// <summary>
    /// The start record when it has exactly the shape of ADR-0034 §5, else null (a final <c>fieldops.entry_invalid</c>).
    /// The field app checks the same shape before signing (shared vectors, TC-P2-FO-012).
    /// </summary>
    public static StartRecord? ReadRecord(JsonElement record)
    {
        if (!RecordFields.HasOnly(record, Required, Optional)
            || !RecordFields.Uuid(record, "rootId", out var rootId) || !RecordFields.WholeNumber(record, "version", 1, 1, out _)
            || !RecordFields.Uuid(record, "assetId", out var assetId) || !RecordFields.Uuid(record, "meterId", out var meterId)
            || !RecordFields.Instant(record, "startedAt", out var startedAt) || !RecordFields.MeterValue(record, "startValue", out var startValue)
            || !RecordFields.WholeNumber(record, "fuelStartPercent", 0, 100, out var fuel) || !RecordFields.ContentHash(record, "startPhoto", out var photo)
            || !RecordFields.OptionalText(record, "remarks", ShiftEntryRules.MaxRemarks, out var remarks))
        {
            return null;
        }

        Guid? previousRootId = null;
        if (record.TryGetProperty("previousRootId", out _))
        {
            if (!RecordFields.Uuid(record, "previousRootId", out var previous) || previous == rootId)
            {
                return null;
            }

            previousRootId = previous;
        }

        return new StartRecord(rootId, assetId, meterId, startedAt, startValue, fuel, photo, remarks, previousRootId);
    }

    public async Task<HandlerOutcome> HandleAsync(VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(transaction);
        var (start, problem) = await AcceptAsync(command, transaction, cancellationToken).ConfigureAwait(false);
        if (start is null)
        {
            return problem!;
        }

        var shift = await shifts.ResolveAsync(command.SiteId, start.Record.StartedAt, cancellationToken).ConfigureAwait(false);
        var flags = await StartFlagsAsync(start, shift, cancellationToken).ConfigureAwait(false);
        var entry = NewEntry(start, shift, flags);
        store.Add(entry);
        await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        await FindingsAsync(entry, start.Call, cancellationToken).ConfigureAwait(false);
        var rootId = start.Record.RootId;
        return flags.Count == 0 ? new HandlerOutcome.Accepted(rootId) : new HandlerOutcome.Conflict(rootId, flags);
    }

    /// <summary>A start that passed every check: its record, the signed call, the meter, the segment it continues and its number.</summary>
    private sealed record AcceptedStart(StartRecord Record, SignedCall Call, MeterSummary Meter, ShiftEntryVersion? Previous)
    {
        public int SegmentNo => (Previous?.SegmentNo ?? 0) + 1;
    }

    /// <summary>
    /// The checks before anything is written: the record's shape and signature binding, the meter on this machine, an
    /// entry not seen before, the previous segment of a handover here, and the envelope accepted by Trust.
    /// </summary>
    private async Task<(AcceptedStart? Start, HandlerOutcome.Rejected? Problem)> AcceptAsync(VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
        if (!command.Payload.TryGetProperty("record", out var json) || ReadRecord(json) is not { } record)
        {
            return (null, SignedRecord.Invalid);
        }

        var (signed, problem) = SignedRecord.Read(command.Payload, record.RootId, 1);
        if (signed is null)
        {
            return (null, problem);
        }

        var meter = await meters.FindAsync(record.MeterId, cancellationToken).ConfigureAwait(false);
        if (meter is null || meter.AssetId != record.AssetId)
        {
            return (null, MeterUnknown);
        }

        var call = new SignedCall(signed, command, transaction);
        return await AcceptSegmentAsync(record, call, meter, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The segment's own checks, in the upload's transaction: new, its handover known, its envelope recorded.</summary>
    private async Task<(AcceptedStart? Start, HandlerOutcome.Rejected? Problem)> AcceptSegmentAsync(StartRecord record, SignedCall call, MeterSummary meter, CancellationToken cancellationToken)
    {
        await store.JoinAsync(call.Transaction, cancellationToken).ConfigureAwait(false);
        if (await store.LatestAsync(record.RootId, cancellationToken).ConfigureAwait(false) is not null)
        {
            return (null, EntryExists);
        }

        var previous = record.PreviousRootId is { } previousId ? await store.LatestAsync(previousId, cancellationToken).ConfigureAwait(false) : null;
        if (record.PreviousRootId is not null && previous?.AssetId != record.AssetId)
        {
            return (null, PreviousUnknown);
        }

        var refused = await call.RecordEnvelopeAsync(envelopes, tenant, cancellationToken).ConfigureAwait(false);
        return refused is null ? (new AcceptedStart(record, call, meter, previous), null) : (null, refused);
    }

    /// <summary>The clock offset the command reports (its shape was checked when the payload was read).</summary>
    internal static long ClockOffset(VerifiedCommand command) => SignedRecord.TryClockOffset(command.Payload, out var offset) ? offset : 0;

    /// <summary>Whether the operator has another segment sharing time with <c>[from, to)</c> (OVERLAP, TC-P2-FO-011).</summary>
    internal static async Task<bool> OverlapsAsync(IShiftEntryStore store, ShiftEntryVersion segment, DateTimeOffset? to, CancellationToken cancellationToken) =>
        (await store.SegmentsOfOperatorAsync(segment.OperatorId, segment.RootId, segment.StartedAt, to, cancellationToken).ConfigureAwait(false))
            .Any(other => ShiftEntryRules.Overlaps(segment.StartedAt, to, other.StartedAt, ShiftEntryRules.RunsUntil(other)));

    /// <summary>
    /// What a start is flagged with when it arrives: a meter value that does not continue the last end (RULE-FO-01), a
    /// time the operator was on another machine, a machine not on this site, no shift then, a machine held as unsafe.
    /// </summary>
    private async Task<List<string>> StartFlagsAsync(AcceptedStart start, ResolvedShift? shift, CancellationToken cancellationToken)
    {
        var record = start.Record;
        var continues = await ContinuesFromAsync(start.Previous, record, cancellationToken).ConfigureAwait(false);
        var flags = new List<string>(ShiftEntryRules.StartFlags(continues, record.StartValue));
        var others = await store.SegmentsOfOperatorAsync(start.Call.Evidence.Signer, record.RootId, record.StartedAt, null, cancellationToken).ConfigureAwait(false);
        var raised = new (bool Raised, string Flag)[]
        {
            (others.Any(other => ShiftEntryRules.Overlaps(record.StartedAt, null, other.StartedAt, ShiftEntryRules.RunsUntil(other))), ShiftEntryFlags.Overlap),
            (start.Meter.SiteAt(record.StartedAt) != start.Call.Command.SiteId, ShiftEntryFlags.AssetNotOnSite),
            (shift is null, ShiftEntryFlags.OutsidePattern),
            (await store.HeldAtAsync(record.AssetId, record.StartedAt, cancellationToken).ConfigureAwait(false), ShiftEntryFlags.AssetUnsafe),
        };
        flags.AddRange(raised.Where(r => r.Raised).Select(r => r.Flag));
        return flags;
    }

    /// <summary>The entry's first version: open, with the start the operator signed and the shift it falls in.</summary>
    private ShiftEntryVersion NewEntry(AcceptedStart start, ResolvedShift? shift, List<string> flags)
    {
        var (record, signed, command) = (start.Record, start.Call.Evidence, start.Call.Command);
        return new()
        {
            TenantId = tenant.Current ?? throw new InvalidOperationException("A sync command is handled in its tenant."),
            RootId = record.RootId,
            Version = 1,
            Status = ShiftEntryStatus.Open,
            SiteId = command.SiteId,
            AssetId = record.AssetId,
            MeterId = record.MeterId,
            MeterKind = start.Meter.Kind,
            OperatorId = signed.Signer,
            SegmentNo = start.SegmentNo,
            PreviousRootId = record.PreviousRootId,
            ShiftDate = shift?.Date,
            ShiftCode = shift?.Code,
            ShiftStartsAt = shift?.StartsAt,
            ShiftEndsAt = shift?.EndsAt,
            StartedAt = record.StartedAt,
            StartValue = record.StartValue,
            StartPosition = signed.Position,
            FuelStartPercent = record.FuelPercent,
            StartPhoto = record.Photo,
            Remarks = record.Remarks,
            Estimated = start.Meter.Status == "failed",
            Flags = flags,
            EnvelopeId = signed.EnvelopeId,
            CommandId = command.CommandId,
            DeviceId = command.DeviceId,
            ReceivedAt = command.ReceivedAt,
        };
    }

    /// <summary>The integrity rules a saved start feeds, in the upload's transaction: continuity, photo, clock, geofence, signer, checklist.</summary>
    private async Task FindingsAsync(ShiftEntryVersion entry, SignedCall call, CancellationToken cancellationToken)
    {
        var (signed, command, transaction) = (call.Evidence, call.Command, call.Transaction);
        var (rootId, siteId) = (entry.RootId, entry.SiteId);
        await IntegrityFindings.SyncContinuityAsync(store, meterEvents, integrity, transaction, entry.MeterId, entry.MeterKind, siteId, cancellationToken).ConfigureAwait(false);
        await IntegrityFindings.SyncPhotoAsync(store, integrity, transaction, command.Payload, signed.EnvelopeId, rootId, "start", entry.StartPhoto, null, siteId, cancellationToken)
            .ConfigureAwait(false);
        await IntegrityFindings.SyncClockAsync(integrity, transaction, signed, ClockOffset(command), command.ReceivedAt, rootId, "start", siteId, cancellationToken)
            .ConfigureAwait(false);
        await IntegrityFindings.SyncGeofenceAsync(geofence, integrity, transaction, signed, rootId, "start", siteId, cancellationToken).ConfigureAwait(false);
        await IntegrityFindings.SyncSignerAsync(signers, integrity, transaction, signed, rootId, "start", siteId, cancellationToken).ConfigureAwait(false);
        if (await assets.FindAsync(entry.AssetId, cancellationToken).ConfigureAwait(false) is { } asset)
        {
            await IntegrityFindings.SyncChecklistAsync(store, integrity, transaction, entry, asset.Type, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The end a start should continue (RULE-FO-01): the previous segment's end in a handover, otherwise the end of the
    /// meter's last segment before the start. None while that segment is open (its end is missing or not here yet):
    /// nothing is compared, and P2.7 re-evaluates in shift-time order.
    /// </summary>
    private async Task<decimal?> ContinuesFromAsync(ShiftEntryVersion? previous, StartRecord record, CancellationToken cancellationToken)
    {
        if (previous is not null && previous.MeterId == record.MeterId)
        {
            return previous.EndValue;
        }

        return (await store.LastSegmentOfMeterAsync(record.MeterId, record.RootId, record.StartedAt, cancellationToken).ConfigureAwait(false))?.EndValue;
    }
}
