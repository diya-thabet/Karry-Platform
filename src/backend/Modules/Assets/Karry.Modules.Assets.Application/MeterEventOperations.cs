using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Storage;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Assets.Application;

/// <summary>What happened to a meter (replaced, reset, failed, repaired) with its photos (US-P2-AST-01, 02; ADR-0036 §5).</summary>
public sealed class MeterEventOperations(IMeterStore store, AssetOperations assets, IObjectStore files, ICallerAccess caller, ITenantContext tenant, TimeProvider clock)
{
    public static readonly Error EvidenceNotFound = Error.NotFound("assets.meter_evidence_not_found", "No such photo on this meter.");

    private readonly CallersMeters found = new(store, assets);

    private readonly MeterEventPhotos photos = new(files, tenant);

    /// <summary>
    /// Records a meter event (US-P2-AST-01, 02; ADR-0036 §5) by a person who manages the machine, ledgered under their
    /// name; the continuity of the meter's entries is re-evaluated when the event is dispatched (FieldOps).
    /// </summary>
    public async Task<Result<MeterEvent>> RecordEventAsync(AssetId assetId, MeterId meterId, MeterEventInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var meter = await found.ManagedAsync(assetId, meterId, cancellationToken).ConfigureAwait(false);
        if (!meter.IsSuccess)
        {
            return meter.Error;
        }

        var kind = MeterRules.EventKind(input.Kind);
        if (!kind.IsSuccess)
        {
            return kind.Error;
        }

        if (input.OccurredAt is not { } occurredAt)
        {
            return MeterRules.EventOccurredAtMissing;
        }

        if (await photos.ProblemAsync(meterId, input.Photos, cancellationToken).ConfigureAwait(false) is { } problem)
        {
            return problem;
        }

        var reported = new MeterEventReport(kind.Value, occurredAt, input.ValueBefore, input.ValueAfter, input.Reason, input.Photos);
        var recorded = meter.Value.RecordEvent(clock, reported, caller.Subject);
        if (!recorded.IsSuccess)
        {
            return recorded;
        }

        return await store.TrySaveAsync(meter.Value, cancellationToken).ConfigureAwait(false) ? recorded : MeterOperations.Changed;
    }

    /// <summary>
    /// A photo for a meter event (ADR-0036 §5), uploaded before the event that names it: a JPEG, PNG or WebP of at most
    /// 5 MB, kept under the company's prefix by its fingerprint (the same photo twice is one object). Returns its
    /// <c>sha256:</c> reference.
    /// </summary>
    public async Task<Result<string>> UploadEvidenceAsync(AssetId assetId, MeterId meterId, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        var meter = await found.ManagedAsync(assetId, meterId, cancellationToken).ConfigureAwait(false);
        if (!meter.IsSuccess)
        {
            return meter.Error;
        }

        return await photos.KeepAsync(meterId, content, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A photo of a meter event, for a person who sees the machine.</summary>
    public async Task<Result<StoredObject>> EvidenceAsync(AssetId assetId, MeterId meterId, string sha256, CancellationToken cancellationToken)
    {
        var asset = await assets.GetAsync(assetId, cancellationToken).ConfigureAwait(false);
        if (!asset.IsSuccess)
        {
            return asset.Error;
        }

        var reference = "sha256:" + sha256;
        if (!photos.CanHold(reference))
        {
            return EvidenceNotFound;
        }

        if (await found.OfAssetAsync(assetId, meterId, cancellationToken).ConfigureAwait(false) is null)
        {
            return EvidenceNotFound;
        }

        return await photos.FindAsync(meterId, reference, cancellationToken).ConfigureAwait(false) is { } stored ? stored : EvidenceNotFound;
    }

    /// <summary>The events of a meter of an asset the caller sees, oldest first.</summary>
    public async Task<Result<IReadOnlyList<MeterEvent>>> EventsAsync(AssetId assetId, MeterId meterId, CancellationToken cancellationToken)
    {
        var meter = await found.VisibleAsync(assetId, meterId, cancellationToken).ConfigureAwait(false);
        return meter.IsSuccess ? Result.Success(await store.EventsAsync(meterId, cancellationToken).ConfigureAwait(false)) : meter.Error;
    }
}
