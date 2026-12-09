using System.Text.RegularExpressions;
using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Fuel.Domain;

public readonly record struct StorageId(Guid Value) : IEntityId<StorageId>
{
    public static StorageId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>Where fuel is kept (US-P3-FUEL-01 AC1): a tank that stays, or a bowser that is driven to the machines.</summary>
public enum StorageKind
{
    Tank,
    Bowser,
}

public enum FuelProduct
{
    Diesel,
    Petrol,
    AdBlue,
}

public enum StorageStatus
{
    Active,
    Archived,
}

/// <summary>What a storage is for good: its site, its code, what kind it is and what it holds (its stock history is of that product).</summary>
public sealed record StorageIdentity
{
    public required Guid SiteId { get; init; }

    public required string Code { get; init; }

    public required StorageKind Kind { get; init; }

    public required FuelProduct Product { get; init; }
}

/// <summary>What may change: the name, the capacity in litres and the dispenser's meter (totalizer), when it has one.</summary>
public sealed record StorageDetails
{
    public required string Name { get; init; }

    public required decimal CapacityLitres { get; init; }

    public string? MeterSerial { get; init; }
}

public static partial class StorageRules
{
    public const int CodeMaxLength = 20;
    public const int NameMaxLength = 100;
    public const int MeterSerialMaxLength = 50;
    public const decimal MaxCapacityLitres = 9_999_999.99m;

    public static readonly Error CodeInvalid = Error.Validation("fuel.storage_code_invalid", "A code is 1 to 20 letters, digits, dots, dashes or slashes.");

    public static readonly Error NameInvalid = Error.Validation("fuel.storage_name_invalid", "A name is 1 to 100 characters.");

    public static readonly Error KindInvalid = Error.Validation("fuel.storage_kind_invalid", "A storage is a tank or a bowser.");

    public static readonly Error ProductInvalid = Error.Validation("fuel.storage_product_invalid", "The product is diesel, petrol or adblue.");

    public static readonly Error CapacityInvalid = Error.Validation(
        "fuel.storage_capacity_invalid", "The capacity is more than 0 and at most 9999999.99 litres, to 0.01 L.");

    public static readonly Error MeterInvalid = Error.Validation("fuel.storage_meter_invalid", "A meter's serial number is at most 50 characters.");

    public static Result<string> Code(string? code)
    {
        var trimmed = code?.Trim().ToUpperInvariant() ?? string.Empty;
        return CodePattern().IsMatch(trimmed) ? trimmed : CodeInvalid;
    }

    public static Result<StorageKind> Kind(string? kind) => Named<StorageKind>(kind, KindInvalid);

    public static Result<FuelProduct> Product(string? product) => Named<FuelProduct>(product, ProductInvalid);

    public static Result<StorageDetails> Details(string? name, decimal? capacityLitres, string? meterSerial)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > NameMaxLength)
        {
            return NameInvalid;
        }

        if (capacityLitres is not { } capacity || !Fits(capacity))
        {
            return CapacityInvalid;
        }

        var meter = string.IsNullOrWhiteSpace(meterSerial) ? null : meterSerial.Trim();
        return meter?.Length > MeterSerialMaxLength
            ? MeterInvalid
            : new StorageDetails { Name = trimmed, CapacityLitres = capacity, MeterSerial = meter };
    }

    private static bool Fits(decimal capacity) => capacity is > 0m and <= MaxCapacityLitres && decimal.Round(capacity, 2) == capacity;

    /// <summary>The value named, in any case; a number is not a name.</summary>
    private static Result<T> Named<T>(string? text, Error invalid)
        where T : struct, Enum
    {
        foreach (var value in Enum.GetValues<T>())
        {
            if (string.Equals(value.ToString(), text, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return invalid;
    }

    [GeneratedRegex("^[A-Z0-9][A-Z0-9./-]{0,19}$")]
    private static partial Regex CodePattern();
}

public sealed record StorageSnapshot
{
    public required StorageIdentity Identity { get; init; }

    public required StorageDetails Details { get; init; }
}

[EventType("fuel.storage_registered.v1")]
[AuditSubject("fuel_storage", nameof(StorageId))]
public sealed record StorageRegistered(Guid StorageId, StorageSnapshot Storage, string? Actor) : DomainEvent;

[EventType("fuel.storage_changed.v1")]
[AuditSubject("fuel_storage", nameof(StorageId))]
public sealed record StorageChanged(Guid StorageId, StorageDetails Before, StorageDetails After, string? Actor) : DomainEvent;

[EventType("fuel.storage_archived.v1")]
[AuditSubject("fuel_storage", nameof(StorageId))]
public sealed record StorageArchived(Guid StorageId, string Code, string? Actor) : DomainEvent;

[EventType("fuel.storage_restored.v1")]
[AuditSubject("fuel_storage", nameof(StorageId))]
public sealed record StorageRestored(Guid StorageId, string Code, string? Actor) : DomainEvent;

/// <summary>A fuel tank or bowser of one site (US-P3-FUEL-01, ADR-0046). Never deleted: archived, keeping its code.</summary>
public sealed class FuelStorage : AggregateRoot<StorageId>, ITenantOwned
{
    private FuelStorage(StorageId id, TenantId tenantId)
        : base(id)
    {
        TenantId = tenantId;
    }

    // EF Core
    private FuelStorage()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public Guid SiteId { get; private set; }

    public string Code { get; private set; } = null!;

    public StorageKind Kind { get; private set; }

    public FuelProduct Product { get; private set; }

    public string Name { get; private set; } = null!;

    public decimal CapacityLitres { get; private set; }

    public string? MeterSerial { get; private set; }

    public StorageStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    /// <summary>The record version (PostgreSQL <c>xmin</c>), sent back as <c>If-Match</c>.</summary>
    public uint Version { get; private set; }

    public StorageIdentity Identity => new() { SiteId = SiteId, Code = Code, Kind = Kind, Product = Product };

    public StorageDetails Details => new() { Name = Name, CapacityLitres = CapacityLitres, MeterSerial = MeterSerial };

    public static FuelStorage Register(TimeProvider clock, TenantId tenant, StorageSnapshot storage, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(storage);
        var at = clock.GetUtcNow();
        var registered = new FuelStorage(EntityId.New<StorageId>(clock), tenant)
        {
            SiteId = storage.Identity.SiteId,
            Code = storage.Identity.Code,
            Kind = storage.Identity.Kind,
            Product = storage.Identity.Product,
            Status = StorageStatus.Active,
            CreatedAt = at,
            ChangedAt = at,
        };
        registered.Apply(storage.Details);
        registered.Raise(new StorageRegistered(registered.Id.Value, storage, actor) { OccurredAt = at });
        return registered;
    }

    /// <summary>New details; false when nothing changed (no ledger entry).</summary>
    public bool Change(TimeProvider clock, StorageDetails details, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(details);
        var before = Details;
        if (before == details)
        {
            return false;
        }

        Apply(details);
        ChangedAt = clock.GetUtcNow();
        Raise(new StorageChanged(Id.Value, before, details, actor) { OccurredAt = ChangedAt });
        return true;
    }

    /// <summary>Takes the storage out of use or brings it back; false when it already is as asked.</summary>
    public bool SetStatus(TimeProvider clock, StorageStatus status, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (status == Status)
        {
            return false;
        }

        Status = status;
        ChangedAt = clock.GetUtcNow();
        Raise(status == StorageStatus.Archived
            ? new StorageArchived(Id.Value, Code, actor) { OccurredAt = ChangedAt }
            : new StorageRestored(Id.Value, Code, actor) { OccurredAt = ChangedAt });
        return true;
    }

    private void Apply(StorageDetails details)
    {
        Name = details.Name;
        CapacityLitres = details.CapacityLitres;
        MeterSerial = details.MeterSerial;
    }
}
