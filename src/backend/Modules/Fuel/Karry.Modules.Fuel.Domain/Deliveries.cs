using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Fuel.Domain;

public readonly record struct DeliveryId(Guid Value) : IEntityId<DeliveryId>
{
    public static DeliveryId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>What a delivery stored with flags can carry besides <see cref="DipFlags"/>.</summary>
public static class DeliveryFlags
{
    /// <summary>The delivery's dips could not both be read in litres, so the measured quantity is unknown.</summary>
    public const string NotMeasurable = "DELIVERY_NOT_MEASURABLE";

    /// <summary>The note's litres differ from what the dips measure by more than the company's tolerance (RULE-FUEL-01).</summary>
    public const string VarianceFromDips = "DELIVERY_VARIANCE";
}

/// <summary>The rule a delivery is checked by when it arrives (RULE-FUEL-01).</summary>
public static class DeliveryRules
{
    /// <summary>The note and the dips may differ by this much, in percent of the note, before the delivery is flagged.</summary>
    public const decimal DefaultVariancePercent = 1m;

    /// <summary>How far the dips are from the note, in percent of the note to 0.001.</summary>
    public static decimal VariancePercent(decimal delivered, decimal measured) =>
        delivered > 0 ? Math.Round(Math.Abs(delivered - measured) / delivered * 100m, 3, MidpointRounding.ToEven) : 0m;

    /// <summary>Strictly beyond the tolerance, on the exact litres.</summary>
    public static bool Exceeds(decimal delivered, decimal measured, decimal tolerancePercent) =>
        Math.Abs(delivered - measured) * 100m > tolerancePercent * delivered;
}

/// <summary>What the supplier's note says: who, the note's number, the litres ordered and the litres the supplier delivered.</summary>
public sealed record DeliveryNote
{
    public required string Supplier { get; init; }

    public required string NoteNumber { get; init; }

    public required decimal OrderedLitres { get; init; }

    public required decimal DeliveredLitres { get; init; }
}

/// <summary>The two dipstick readings around the delivery, the fuel's temperature if taken, and the photos signed with them.</summary>
public sealed record DeliveryMeasure
{
    public required StorageId StorageId { get; init; }

    public required DateTimeOffset At { get; init; }

    public required int DipBeforeMm { get; init; }

    public required int DipAfterMm { get; init; }

    public decimal? TemperatureC { get; init; }

    public required string NotePhoto { get; init; }

    public string? MeterPhoto { get; init; }
}

/// <summary>The litres the table read from the two dips: each, and the difference (what really went in).</summary>
public sealed record DeliveryLitresRead
{
    public decimal? LitresBefore { get; init; }

    public decimal? LitresAfter { get; init; }

    public int? CalibrationNumber { get; init; }

    public IReadOnlyList<string> Flags { get; init; } = [];

    /// <summary>The litres the dips say went in; null when either dip could not be read.</summary>
    public decimal? Measured => LitresAfter - LitresBefore;
}

/// <summary>A new stored delivery.</summary>
public sealed record DeliveryEntry
{
    public required DeliveryId Id { get; init; }

    public required DeliveryNote Note { get; init; }

    public required DeliveryMeasure Measure { get; init; }

    public required DeliveryLitresRead Read { get; init; }

    public required SignedProvenance Provenance { get; init; }
}

[EventType("fuel.delivery_recorded.v1")]
[AuditSubject("fuel_storage", nameof(StorageId))]
public sealed record DeliveryRecorded : DomainEvent
{
    public required Guid StorageId { get; init; }

    public required Guid DeliveryId { get; init; }

    public required string Supplier { get; init; }

    public required string NoteNumber { get; init; }

    public required decimal DeliveredLitres { get; init; }

    public decimal? MeasuredLitres { get; init; }

    public required Guid Signer { get; init; }

    public required IReadOnlyList<string> Flags { get; init; }
}

/// <summary>
/// A fuel delivery signed on a tablet (US-P3-FUEL-02 AC1, ADR-0046): the supplier's note and the dips before and after.
/// The tablet signs millimetres, the server reads litres. The note's quantity is the supplier's claim; the dips'
/// difference is the measure, and P3.10's rule compares them. Never changed or deleted.
/// </summary>
public sealed class FuelDelivery : AggregateRoot<DeliveryId>, ITenantOwned
{
    private FuelDelivery(DeliveryId id, TenantId tenantId)
        : base(id)
    {
        TenantId = tenantId;
    }

    // EF Core
    private FuelDelivery()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public StorageId StorageId { get; private set; }

    public Guid SiteId { get; private set; }

    public string Supplier { get; private set; } = null!;

    public string NoteNumber { get; private set; } = null!;

    public decimal OrderedLitres { get; private set; }

    public decimal DeliveredLitres { get; private set; }

    public int DipBeforeMm { get; private set; }

    public int DipAfterMm { get; private set; }

    public decimal? TemperatureC { get; private set; }

    public DateTimeOffset At { get; private set; }

    public string NotePhoto { get; private set; } = null!;

    public string? MeterPhoto { get; private set; }

    public decimal? LitresBefore { get; private set; }

    public decimal? LitresAfter { get; private set; }

    public decimal? MeasuredLitres { get; private set; }

    public int? CalibrationNumber { get; private set; }

    public IReadOnlyList<string> Flags { get; private set; } = [];

    public Guid SignerId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid EnvelopeId { get; private set; }

    public Guid CommandId { get; private set; }

    public string RecordHash { get; private set; } = null!;

    public DateTimeOffset ReceivedAt { get; private set; }

    public static FuelDelivery Record(TimeProvider clock, TenantId tenant, DeliveryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(entry);
        var (note, measure, read, from) = (entry.Note, entry.Measure, entry.Read, entry.Provenance);
        var at = clock.GetUtcNow();
        var delivery = new FuelDelivery(entry.Id, tenant)
        {
            StorageId = measure.StorageId,
            SiteId = from.SiteId,
            Supplier = note.Supplier,
            NoteNumber = note.NoteNumber,
            OrderedLitres = note.OrderedLitres,
            DeliveredLitres = note.DeliveredLitres,
            DipBeforeMm = measure.DipBeforeMm,
            DipAfterMm = measure.DipAfterMm,
            TemperatureC = measure.TemperatureC,
            At = measure.At,
            NotePhoto = measure.NotePhoto,
            MeterPhoto = measure.MeterPhoto,
            LitresBefore = read.LitresBefore,
            LitresAfter = read.LitresAfter,
            MeasuredLitres = read.Measured,
            CalibrationNumber = read.CalibrationNumber,
            Flags = read.Flags,
            SignerId = from.SignerId,
            DeviceId = from.DeviceId,
            EnvelopeId = from.EnvelopeId,
            CommandId = from.CommandId,
            RecordHash = from.RecordHash,
            ReceivedAt = at,
        };
        delivery.Raise(new DeliveryRecorded
        {
            StorageId = measure.StorageId.Value,
            DeliveryId = entry.Id.Value,
            Supplier = note.Supplier,
            NoteNumber = note.NoteNumber,
            DeliveredLitres = note.DeliveredLitres,
            MeasuredLitres = read.Measured,
            Signer = from.SignerId,
            Flags = read.Flags,
            OccurredAt = at,
        });
        return delivery;
    }
}
