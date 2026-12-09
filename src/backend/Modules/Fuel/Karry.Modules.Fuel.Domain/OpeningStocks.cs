using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Fuel.Domain;

public readonly record struct OpeningStockId(Guid Value) : IEntityId<OpeningStockId>
{
    public static OpeningStockId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>What was measured: the dip, the litres the table in force read from it, and the day it was taken.</summary>
public sealed record StockMeasure
{
    public required DateOnly On { get; init; }

    public required decimal DipCm { get; init; }

    public required decimal Litres { get; init; }

    public required int CalibrationNumber { get; init; }
}

[EventType("fuel.opening_stock_recorded.v1")]
[AuditSubject("fuel_storage", nameof(StorageId))]
public sealed record OpeningStockRecorded : DomainEvent
{
    public required Guid StorageId { get; init; }

    public required int Number { get; init; }

    public required StockMeasure Measure { get; init; }

    public string? Reason { get; init; }

    public string? Actor { get; init; }
}

/// <summary>What a new opening stock says; the first of a storage needs no reason, a correction does.</summary>
public sealed record OpeningDraft
{
    public required StorageId StorageId { get; init; }

    public required int Number { get; init; }

    public required StockMeasure Measure { get; init; }

    public string? Reason { get; init; }
}

/// <summary>
/// The stock a storage starts from (US-P3-FUEL-01 AC2, ADR-0046): declared by a person after a fresh sign-in, in the
/// ledger under their name. Never changed: a correction is a new one with its reason, and the last one counts.
/// </summary>
public sealed class OpeningStock : AggregateRoot<OpeningStockId>, ITenantOwned
{
    public const int ReasonMinLength = 10;

    public const int ReasonMaxLength = 500;

    public static readonly Error ReasonInvalid = Error.Validation(
        "fuel.opening_reason_invalid", "Correcting the opening stock needs a reason of 10 to 500 characters.");

    private OpeningStock(OpeningStockId id, TenantId tenantId)
        : base(id)
    {
        TenantId = tenantId;
    }

    // EF Core
    private OpeningStock()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public StorageId StorageId { get; private set; }

    /// <summary>1 for the first; each correction is the next.</summary>
    public int Number { get; private set; }

    public DateOnly On { get; private set; }

    public decimal DipCm { get; private set; }

    public decimal Litres { get; private set; }

    public int CalibrationNumber { get; private set; }

    public string? Reason { get; private set; }

    /// <summary>Who declared it.</summary>
    public string? RecordedBy { get; private set; }

    public DateTimeOffset RecordedAt { get; private set; }

    public static Result<OpeningStock> Record(TimeProvider clock, TenantId tenant, OpeningDraft draft, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(draft);
        var reason = string.IsNullOrWhiteSpace(draft.Reason) ? null : draft.Reason.Trim();
        if (draft.Number > 1 && reason?.Length is not (>= ReasonMinLength and <= ReasonMaxLength))
        {
            return ReasonInvalid;
        }

        var at = clock.GetUtcNow();
        var opening = new OpeningStock(EntityId.New<OpeningStockId>(clock), tenant)
        {
            StorageId = draft.StorageId,
            Number = draft.Number,
            On = draft.Measure.On,
            DipCm = draft.Measure.DipCm,
            Litres = draft.Measure.Litres,
            CalibrationNumber = draft.Measure.CalibrationNumber,
            Reason = draft.Number > 1 ? reason : null,
            RecordedBy = actor,
            RecordedAt = at,
        };
        opening.Raise(new OpeningStockRecorded
        {
            StorageId = draft.StorageId.Value,
            Number = draft.Number,
            Measure = draft.Measure,
            Reason = opening.Reason,
            Actor = actor,
            OccurredAt = at,
        });
        return opening;
    }
}
