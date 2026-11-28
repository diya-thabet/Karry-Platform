using Karry.BuildingBlocks.Sync;
using Karry.Modules.FieldOps.Domain;

namespace Karry.Modules.FieldOps.Application;

/// <summary>Persistence port of shift entries, in the upload's transaction (ADR-0031 §2).</summary>
public interface IShiftEntryStore
{
    /// <summary>Joins the upload's transaction; called before the first query.</summary>
    Task JoinAsync(ISyncTransaction transaction, CancellationToken cancellationToken);

    /// <summary>The highest version of an entry, or null when the entry is unknown in this company.</summary>
    Task<ShiftEntryVersion?> LatestAsync(Guid rootId, CancellationToken cancellationToken);

    /// <summary>The current version of the last other entry on <paramref name="meterId"/> that started before <paramref name="before"/>.</summary>
    Task<ShiftEntryVersion?> LastSegmentOfMeterAsync(Guid meterId, Guid exceptRootId, DateTimeOffset before, CancellationToken cancellationToken);

    /// <summary>
    /// The current versions of the operator's other entries that may share time with <c>[from, to)</c> (no
    /// <paramref name="to"/>: still running); the caller decides with <see cref="ShiftEntryRules.Overlaps"/>.
    /// </summary>
    Task<IReadOnlyList<ShiftEntryVersion>> SegmentsOfOperatorAsync(Guid operatorId, Guid exceptRootId, DateTimeOffset from, DateTimeOffset? to, CancellationToken cancellationToken);

    /// <summary>The other entries (any version) whose start or end photo is <paramref name="photo"/> (RULE-FO-06).</summary>
    Task<IReadOnlyList<Guid>> EntriesWithPhotoAsync(string photo, Guid exceptRootId, CancellationToken cancellationToken);

    /// <summary>The current versions of every entry on <paramref name="meterId"/> (the continuity check, ADR-0036 §4).</summary>
    Task<IReadOnlyList<ShiftEntryVersion>> SegmentsOfMeterAsync(Guid meterId, CancellationToken cancellationToken);

    /// <summary>Whether the machine was held as unsafe at <paramref name="instant"/>: a hold opened by then and not released by then (ADR-0035 §4).</summary>
    Task<bool> HeldAtAsync(Guid assetId, DateTimeOffset instant, CancellationToken cancellationToken);

    /// <summary>The newest checklist version of the machine type published by <paramref name="instant"/>, or null when there is none.</summary>
    Task<ChecklistTemplate?> ChecklistInForceAsync(string assetType, DateTimeOffset instant, CancellationToken cancellationToken);

    /// <summary>Whether the operator signed a checklist of the machine submitted within <c>[from, to]</c> (RULE-FO-10).</summary>
    Task<bool> CheckedAsync(Guid assetId, Guid operatorId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    /// <summary>The starts (version 1) by the operator on the machine within <c>[from, to]</c>: a checklist that arrives late is weighed for them.</summary>
    Task<IReadOnlyList<ShiftEntryVersion>> StartsAsync(Guid assetId, Guid operatorId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    void Add(ShiftEntryVersion version);

    Task SaveAsync(CancellationToken cancellationToken);
}
