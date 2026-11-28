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
        if (!command.Payload.TryGetProperty("record", out var json) || ReadRecord(json) is not { } record)
        {
            return SignedRecord.Invalid;
        }

        var (rootId, assetId, meterId, startedAt, startValue, fuel, photo, remarks, previousRootId) = record;
        var (signed, problem) = SignedRecord.Read(command.Payload, rootId, 1);
        if (signed is null)
        {
            return problem!;
        }

        if (await meters.FindAsync(meterId, cancellationToken).ConfigureAwait(false) is not { } meter || meter.AssetId != assetId)
        {
            return MeterUnknown;
        }

        await store.JoinAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (await store.LatestAsync(rootId, cancellationToken).ConfigureAwait(false) is not null)
        {
            return EntryExists;
        }

        var segmentNo = 1;
        ShiftEntryVersion? previousEntry = null;
        if (previousRootId is { } previousId)
        {
            previousEntry = await store.LatestAsync(previousId, cancellationToken).ConfigureAwait(false);
            if (previousEntry is null || previousEntry.AssetId != assetId)
            {
                return PreviousUnknown;
            }

            segmentNo = previousEntry.SegmentNo + 1;
        }

        if (await signed.RecordAsync(envelopes, tenant, command, transaction, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        var shift = await shifts.ResolveAsync(command.SiteId, startedAt, cancellationToken).ConfigureAwait(false);
        var flags = await StartFlagsAsync(record, previousEntry, signed.Signer, meter, command.SiteId, shift, cancellationToken).ConfigureAwait(false);
        var entry = NewEntry(record, meter, signed, command, segmentNo, shift, flags);
        store.Add(entry);
        await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        await FindingsAsync(entry, signed, command, transaction, cancellationToken).ConfigureAwait(false);
        return flags.Count == 0 ? new HandlerOutcome.Accepted(rootId) : new HandlerOutcome.Conflict(rootId, flags);
    }

    /// <summary>
    /// What a start is flagged with when it arrives: a meter value that does not continue the last end (RULE-FO-01), a
    /// time the operator was on another machine, a machine not on this site, no shift then, a machine held as unsafe.
    /// </summary>
    private async Task<List<string>> StartFlagsAsync(
        StartRecord record, ShiftEntryVersion? previousEntry, Guid operatorId, MeterSummary meter, Guid siteId, ResolvedShift? shift, CancellationToken cancellationToken)
    {
        var continues = await ContinuesFromAsync(previousEntry, record, cancellationToken).ConfigureAwait(false);
        var flags = new List<string>(ShiftEntryRules.StartFlags(continues, record.StartValue));
        if (await OverlapsAsync(store, operatorId, record.RootId, record.StartedAt, null, cancellationToken).ConfigureAwait(false))
        {
            flags.Add(ShiftEntryFlags.Overlap);
        }

        if (meter.SiteAt(record.StartedAt) != siteId)
        {
            flags.Add(ShiftEntryFlags.AssetNotOnSite);
        }

        if (shift is null)
        {
            flags.Add(ShiftEntryFlags.OutsidePattern);
        }

        if (await store.HeldAtAsync(record.AssetId, record.StartedAt, cancellationToken).ConfigureAwait(false))
        {
            flags.Add(ShiftEntryFlags.AssetUnsafe);
        }

        return flags;
    }

    /// <summary>The entry's first version: open, with the start the operator signed and the shift it falls in.</summary>
    private ShiftEntryVersion NewEntry(
        StartRecord record, MeterSummary meter, SignedRecord signed, VerifiedCommand command, int segmentNo, ResolvedShift? shift, List<string> flags) => new()
    {
        TenantId = tenant.Current ?? throw new InvalidOperationException("A sync command is handled in its tenant."),
        RootId = record.RootId,
        Version = 1,
        Status = ShiftEntryStatus.Open,
        SiteId = command.SiteId,
        AssetId = record.AssetId,
        MeterId = record.MeterId,
        MeterKind = meter.Kind,
        OperatorId = signed.Signer,
        SegmentNo = segmentNo,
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
        Estimated = meter.Status == "failed",
        Flags = flags,
        EnvelopeId = signed.EnvelopeId,
        CommandId = command.CommandId,
        DeviceId = command.DeviceId,
        ReceivedAt = command.ReceivedAt,
    };

    /// <summary>The integrity rules a saved start feeds, in the upload's transaction: continuity, photo, clock, geofence, signer, checklist.</summary>
    private async Task FindingsAsync(ShiftEntryVersion entry, SignedRecord signed, VerifiedCommand command, ISyncTransaction transaction, CancellationToken cancellationToken)
    {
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

    /// <summary>The clock offset the command reports (its shape was checked when the payload was read).</summary>
    internal static long ClockOffset(VerifiedCommand command) => SignedRecord.TryClockOffset(command.Payload, out var offset) ? offset : 0;

    /// <summary>Whether the operator has another segment sharing time with <c>[from, to)</c> (OVERLAP, TC-P2-FO-011).</summary>
    internal static async Task<bool> OverlapsAsync(IShiftEntryStore store, Guid operatorId, Guid rootId, DateTimeOffset from, DateTimeOffset? to, CancellationToken cancellationToken) =>
        (await store.SegmentsOfOperatorAsync(operatorId, rootId, from, to, cancellationToken).ConfigureAwait(false))
            .Any(other => ShiftEntryRules.Overlaps(from, to, other.StartedAt, ShiftEntryRules.RunsUntil(other)));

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
