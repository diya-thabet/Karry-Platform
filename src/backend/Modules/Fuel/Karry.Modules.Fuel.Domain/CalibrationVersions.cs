using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Fuel.Domain;

public readonly record struct CalibrationId(Guid Value) : IEntityId<CalibrationId>
{
    public static CalibrationId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

[EventType("fuel.calibration_added.v1")]
[AuditSubject("fuel_storage", nameof(StorageId))]
public sealed record CalibrationAdded : DomainEvent
{
    public required Guid StorageId { get; init; }

    public required int Number { get; init; }

    public required DateOnly EffectiveFrom { get; init; }

    public required IReadOnlyList<CalibrationPoint> Points { get; init; }

    public string? Actor { get; init; }
}

/// <summary>What a new version of a storage's table says: which storage, its number, the day it starts and the table.</summary>
public sealed record CalibrationDraft
{
    public required StorageId StorageId { get; init; }

    public required int Number { get; init; }

    public required DateOnly EffectiveFrom { get; init; }

    public required CalibrationTable Table { get; init; }
}

/// <summary>
/// One version of a storage's calibration table (ADR-0046 §1). Never changed or deleted: a correction is a new version,
/// and what was read from a dip stays as it was read.
/// </summary>
public sealed class CalibrationVersion : AggregateRoot<CalibrationId>, ITenantOwned
{
    private CalibrationVersion(CalibrationId id, TenantId tenantId)
        : base(id)
    {
        TenantId = tenantId;
    }

    // EF Core
    private CalibrationVersion()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public StorageId StorageId { get; private set; }

    /// <summary>1, 2, 3… for one storage.</summary>
    public int Number { get; private set; }

    public DateOnly EffectiveFrom { get; private set; }

    public IReadOnlyList<CalibrationPoint> Points { get; private set; } = [];

    public DateTimeOffset CreatedAt { get; private set; }

    public static CalibrationVersion Add(TimeProvider clock, TenantId tenant, CalibrationDraft draft, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(draft);
        var at = clock.GetUtcNow();
        var version = new CalibrationVersion(EntityId.New<CalibrationId>(clock), tenant)
        {
            StorageId = draft.StorageId,
            Number = draft.Number,
            EffectiveFrom = draft.EffectiveFrom,
            Points = draft.Table.Points,
            CreatedAt = at,
        };
        version.Raise(new CalibrationAdded
        {
            StorageId = draft.StorageId.Value,
            Number = draft.Number,
            EffectiveFrom = draft.EffectiveFrom,
            Points = version.Points,
            Actor = actor,
            OccurredAt = at,
        });
        return version;
    }

    /// <summary>The version in force on a day: the latest to start on or before it, the newest of those starting together.</summary>
    public static CalibrationVersion? InForce(IEnumerable<CalibrationVersion> versions, DateOnly day) =>
        versions.Where(v => v.EffectiveFrom <= day).OrderBy(v => v.EffectiveFrom).ThenBy(v => v.Number).LastOrDefault();
}
