using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Fuel.Domain;

public readonly record struct DipId(Guid Value) : IEntityId<DipId>
{
    public static DipId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>What is wrong with a stored dip, for the rules of P3.10 and the person looking at it. A signed dip is kept, never refused for these.</summary>
public static class DipFlags
{
    /// <summary>No calibration table was in force on the day: the litres are not known yet.</summary>
    public const string NoCalibration = "NO_CALIBRATION";

    /// <summary>The dip is outside the table in force.</summary>
    public const string OutOfRange = "DIP_OUT_OF_RANGE";

    /// <summary>The storage is not on the site of the tablet that sent the dip.</summary>
    public const string NotOnSite = "STORAGE_NOT_ON_SITE";

    /// <summary>The person who signed may not sign on the site (deactivated, moved).</summary>
    public const string SignerNotAllowed = "SIGNER_NOT_ALLOWED";
}

/// <summary>What the attendant measured and signed: the storage, the dip in whole millimetres, when, and the photo of the dipstick.</summary>
public sealed record DipMeasure
{
    public required StorageId StorageId { get; init; }

    public required int DipMm { get; init; }

    public required DateTimeOffset At { get; init; }

    public required string Photo { get; init; }
}

/// <summary>The litres the table in force read from the dip, and which version of the table; none when it could not be read.</summary>
public sealed record DipLitresRead
{
    public decimal? Litres { get; init; }

    public int? CalibrationNumber { get; init; }

    public IReadOnlyList<string> Flags { get; init; } = [];
}

/// <summary>The command a dip came with: who signed, on which tablet and site, in which envelope.</summary>
public sealed record SignedProvenance
{
    public required Guid SiteId { get; init; }

    public required Guid SignerId { get; init; }

    public required Guid DeviceId { get; init; }

    public required Guid EnvelopeId { get; init; }

    public required Guid CommandId { get; init; }

    public required string RecordHash { get; init; }
}

/// <summary>A new stored dip.</summary>
public sealed record DipEntry
{
    public required DipId Id { get; init; }

    public required DipMeasure Measure { get; init; }

    public required DipLitresRead Read { get; init; }

    public required SignedProvenance Provenance { get; init; }
}

[EventType("fuel.dip_recorded.v1")]
[AuditSubject("fuel_storage", nameof(StorageId))]
public sealed record DipRecorded : DomainEvent
{
    public required Guid StorageId { get; init; }

    public required Guid DipId { get; init; }

    public required int DipMm { get; init; }

    public required DateTimeOffset At { get; init; }

    public decimal? Litres { get; init; }

    public required Guid Signer { get; init; }

    public required IReadOnlyList<string> Flags { get; init; }
}

/// <summary>
/// A tank dip signed on a tablet (US-P3-FUEL-04 AC1, ADR-0046). The tablet signs the dip, never the litres: the server
/// reads them from the table in force that day and keeps them with the table's number. Never changed or deleted.
/// </summary>
public sealed class FuelDip : AggregateRoot<DipId>, ITenantOwned
{
    private FuelDip(DipId id, TenantId tenantId)
        : base(id)
    {
        TenantId = tenantId;
    }

    // EF Core
    private FuelDip()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public StorageId StorageId { get; private set; }

    public Guid SiteId { get; private set; }

    /// <summary>The dip in whole millimetres, as signed (0.1 cm is the dipstick's step).</summary>
    public int DipMm { get; private set; }

    public DateTimeOffset At { get; private set; }

    public string Photo { get; private set; } = null!;

    public decimal? Litres { get; private set; }

    public int? CalibrationNumber { get; private set; }

    public IReadOnlyList<string> Flags { get; private set; } = [];

    public Guid SignerId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid EnvelopeId { get; private set; }

    public Guid CommandId { get; private set; }

    public string RecordHash { get; private set; } = null!;

    public DateTimeOffset ReceivedAt { get; private set; }

    public decimal DipCm => DipMm / 10m;

    public static FuelDip Record(TimeProvider clock, TenantId tenant, DipEntry entry)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(entry);
        var (measure, read, from) = (entry.Measure, entry.Read, entry.Provenance);
        var at = clock.GetUtcNow();
        var dip = new FuelDip(entry.Id, tenant)
        {
            StorageId = measure.StorageId,
            SiteId = from.SiteId,
            DipMm = measure.DipMm,
            At = measure.At,
            Photo = measure.Photo,
            Litres = read.Litres,
            CalibrationNumber = read.CalibrationNumber,
            Flags = read.Flags,
            SignerId = from.SignerId,
            DeviceId = from.DeviceId,
            EnvelopeId = from.EnvelopeId,
            CommandId = from.CommandId,
            RecordHash = from.RecordHash,
            ReceivedAt = at,
        };
        dip.Raise(new DipRecorded
        {
            StorageId = measure.StorageId.Value,
            DipId = entry.Id.Value,
            DipMm = measure.DipMm,
            At = measure.At,
            Litres = read.Litres,
            Signer = from.SignerId,
            Flags = read.Flags,
            OccurredAt = at,
        });
        return dip;
    }
}
