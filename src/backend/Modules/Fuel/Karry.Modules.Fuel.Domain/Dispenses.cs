using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Fuel.Domain;

public readonly record struct DispenseId(Guid Value) : IEntityId<DispenseId>
{
    public static DispenseId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>What is off about a refuel; it is stored with these and judged by a person and P3.10's rules, never refused.</summary>
public static class DispenseFlags
{
    /// <summary>More litres than the machine's own tank holds, beyond the tolerance (RULE-FUEL-02).</summary>
    public const string OverTank = "LITRES_OVER_TANK";

    /// <summary>No machine of the company has this ID.</summary>
    public const string AssetUnknown = "ASSET_UNKNOWN";

    /// <summary>The machine was on another site than the tablet's when it was refuelled.</summary>
    public const string AssetNotOnSite = "ASSET_NOT_ON_SITE";

    /// <summary>The person who received the fuel may not sign on the site.</summary>
    public const string ReceiverNotAllowed = "RECEIVER_NOT_ALLOWED";

    /// <summary>The attendant signed as the receiver too: no second person saw it.</summary>
    public const string ReceiverIsAttendant = "RECEIVER_IS_ATTENDANT";

    /// <summary>The refuel's meter reading does not fit the machine's shift entries (RULE-FUEL-03).</summary>
    public const string MeterMismatch = "METER_MISMATCH";

    /// <summary>The refuel was made while the site was not working (RULE-FUEL-07).</summary>
    public const string OutOfHours = "REFUEL_OUT_OF_HOURS";

    /// <summary>The machine's meter has barely moved since its last refuel (RULE-FUEL-06).</summary>
    public const string NoUsage = "NO_USAGE_SINCE_LAST_REFUEL";

    /// <summary>Several small refuels of this machine in a short time (RULE-FUEL-08).</summary>
    public const string FrequentSmall = "FREQUENT_SMALL_REFUELS";
}

/// <summary>The rules a refuel is checked by when it arrives.</summary>
public static class DispenseRules
{
    /// <summary>The default margin: a machine may take up to 5 % over its tank's capacity (a full tank topped up) before the refuel is flagged.</summary>
    public const decimal DefaultMarginPercent = 5m;

    public static bool IsOverTank(decimal litres, decimal? tankLitres, decimal marginPercent) =>
        tankLitres is { } tank && litres > tank * (1m + (marginPercent / 100m));
}

/// <summary>What was dispensed: from which storage to which machine, when, and how many litres.</summary>
public sealed record DispenseMeasure
{
    public required StorageId StorageId { get; init; }

    public required Guid AssetId { get; init; }

    public required DateTimeOffset At { get; init; }

    public required decimal Litres { get; init; }
}

/// <summary>The dispenser's totalizer before and after, and the machine's meter reading if taken.</summary>
public sealed record DispenseReadings
{
    public required decimal TotalizerBefore { get; init; }

    public required decimal TotalizerAfter { get; init; }

    public Guid? MeterId { get; init; }

    public decimal? MeterReading { get; init; }
}

/// <summary>The photos signed with a refuel: the totalizer before and after, and the machine's meter.</summary>
public sealed record DispensePhotos
{
    public required string TotalizerBefore { get; init; }

    public required string TotalizerAfter { get; init; }

    public string? Meter { get; init; }
}

/// <summary>The person who received the fuel and signed beside the attendant (ADR-0052), and the envelope they signed in.</summary>
public sealed record DispenseReceiver
{
    public required Guid UserId { get; init; }

    public required Guid EnvelopeId { get; init; }
}

/// <summary>A new stored refuel.</summary>
public sealed record DispenseEntry
{
    public required DispenseId Id { get; init; }

    public required DispenseMeasure Measure { get; init; }

    public required DispenseReadings Readings { get; init; }

    public required DispensePhotos Photos { get; init; }

    public required SignedProvenance Provenance { get; init; }

    public required DispenseReceiver Receiver { get; init; }

    public IReadOnlyList<string> Flags { get; init; } = [];
}

[EventType("fuel.dispense_recorded.v1")]
[AuditSubject("fuel_storage", nameof(StorageId))]
public sealed record DispenseRecorded : DomainEvent
{
    public required Guid StorageId { get; init; }

    public required Guid DispenseId { get; init; }

    public required Guid AssetId { get; init; }

    public required decimal Litres { get; init; }

    public required Guid Attendant { get; init; }

    public required Guid Receiver { get; init; }

    public required IReadOnlyList<string> Flags { get; init; }
}

/// <summary>
/// A refuel signed by the attendant and the person who received the fuel, on one tablet (US-P3-FUEL-03, ADR-0046,
/// ADR-0052): the machine, the litres, the totalizer before and after with photos, the meter reading. Never changed or deleted.
/// </summary>
public sealed class FuelDispense : AggregateRoot<DispenseId>, ITenantOwned
{
    private FuelDispense(DispenseId id, TenantId tenantId)
        : base(id)
    {
        TenantId = tenantId;
    }

    // EF Core
    private FuelDispense()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public StorageId StorageId { get; private set; }

    public Guid SiteId { get; private set; }

    public Guid AssetId { get; private set; }

    public decimal Litres { get; private set; }

    public decimal TotalizerBefore { get; private set; }

    public decimal TotalizerAfter { get; private set; }

    public Guid? MeterId { get; private set; }

    public decimal? MeterReading { get; private set; }

    public DateTimeOffset At { get; private set; }

    public string TotalizerBeforePhoto { get; private set; } = null!;

    public string TotalizerAfterPhoto { get; private set; } = null!;

    public string? MeterPhoto { get; private set; }

    public IReadOnlyList<string> Flags { get; private set; } = [];

    public Guid SignerId { get; private set; }

    public Guid ReceiverId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid EnvelopeId { get; private set; }

    public Guid ReceiverEnvelopeId { get; private set; }

    public Guid CommandId { get; private set; }

    public string RecordHash { get; private set; } = null!;

    public DateTimeOffset ReceivedAt { get; private set; }

    public static FuelDispense Record(TimeProvider clock, TenantId tenant, DispenseEntry entry)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(entry);
        var (measure, readings, photos, from) = (entry.Measure, entry.Readings, entry.Photos, entry.Provenance);
        var at = clock.GetUtcNow();
        var dispense = new FuelDispense(entry.Id, tenant)
        {
            StorageId = measure.StorageId,
            SiteId = from.SiteId,
            AssetId = measure.AssetId,
            Litres = measure.Litres,
            TotalizerBefore = readings.TotalizerBefore,
            TotalizerAfter = readings.TotalizerAfter,
            MeterId = readings.MeterId,
            MeterReading = readings.MeterReading,
            At = measure.At,
            TotalizerBeforePhoto = photos.TotalizerBefore,
            TotalizerAfterPhoto = photos.TotalizerAfter,
            MeterPhoto = photos.Meter,
            Flags = entry.Flags,
            SignerId = from.SignerId,
            ReceiverId = entry.Receiver.UserId,
            DeviceId = from.DeviceId,
            EnvelopeId = from.EnvelopeId,
            ReceiverEnvelopeId = entry.Receiver.EnvelopeId,
            CommandId = from.CommandId,
            RecordHash = from.RecordHash,
            ReceivedAt = at,
        };
        dispense.Raise(new DispenseRecorded
        {
            StorageId = measure.StorageId.Value,
            DispenseId = entry.Id.Value,
            AssetId = measure.AssetId,
            Litres = measure.Litres,
            Attendant = from.SignerId,
            Receiver = entry.Receiver.UserId,
            Flags = entry.Flags,
            OccurredAt = at,
        });
        return dispense;
    }
}
