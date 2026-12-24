using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Domain;

public readonly record struct WarehouseId(Guid Value) : IEntityId<WarehouseId>
{
    public static WarehouseId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

public enum WarehouseKind
{
    /// <summary>The company's main store, which supplies the others (the "Magasin Général").</summary>
    Central = 1,

    Site = 2,

    Workshop = 3,

    /// <summary>Where worn parts wait to be refurbished or scrapped: it takes nothing else (ADR-0058 §7).</summary>
    Quarantine = 4,
}

public enum WarehouseStatus
{
    Active = 1,

    /// <summary>No longer used: kept with its history, out of the default list, its name still taken.</summary>
    Archived = 2,
}

/// <summary>Whose store it is and the site it stands on.</summary>
public readonly record struct WarehousePlace(TenantId Tenant, Guid SiteId);

/// <summary>What a person gives for a store.</summary>
public sealed record WarehouseSheet
{
    public const int NameMaxLength = 100;

    public required string Name { get; init; }

    public required WarehouseKind Kind { get; init; }

    public static readonly Error NameInvalid = Error.Validation("inventory.warehouse_name_invalid", "A store needs a name of at most 100 characters.");

    public static readonly Error KindUnknown = Error.Validation("inventory.warehouse_kind_unknown", "A store is central, a site store, a workshop store or a quarantine store.");

    public static Result<WarehouseSheet> Of(string? name, string? kind)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > NameMaxLength)
        {
            return NameInvalid;
        }

        return WarehouseKinds.Parse(kind) is { } known ? new WarehouseSheet { Name = trimmed, Kind = known } : KindUnknown;
    }
}

/// <summary>The kinds as they are written on the wire.</summary>
public static class WarehouseKinds
{
    public static WarehouseKind? Parse(string? code) => code switch
    {
        "central" => WarehouseKind.Central,
        "site" => WarehouseKind.Site,
        "workshop" => WarehouseKind.Workshop,
        "quarantine" => WarehouseKind.Quarantine,
        _ => null,
    };

    public static string Code(WarehouseKind kind) => kind switch
    {
        WarehouseKind.Central => "central",
        WarehouseKind.Site => "site",
        WarehouseKind.Workshop => "workshop",
        WarehouseKind.Quarantine => "quarantine",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown store kind."),
    };
}

[EventType("inventory.warehouse_created.v1")]
[AuditSubject("warehouse", nameof(WarehouseId))]
public sealed record WarehouseCreated(Guid WarehouseId, Guid SiteId, WarehouseSheet Sheet, string? Actor) : DomainEvent;

[EventType("inventory.warehouse_changed.v1")]
[AuditSubject("warehouse", nameof(WarehouseId))]
public sealed record WarehouseChanged(Guid WarehouseId, WarehouseSheet Before, WarehouseSheet After, string? Actor) : DomainEvent;

[EventType("inventory.warehouse_archived.v1")]
[AuditSubject("warehouse", nameof(WarehouseId))]
public sealed record WarehouseArchived(Guid WarehouseId, string Name, string? Actor) : DomainEvent;

[EventType("inventory.warehouse_restored.v1")]
[AuditSubject("warehouse", nameof(WarehouseId))]
public sealed record WarehouseRestored(Guid WarehouseId, string Name, string? Actor) : DomainEvent;

/// <summary>
/// A store of the company (US-P5-INV-01). It stands on one site for good (ADR-0056 §2): its stock will. Tenant-owned
/// (RLS), archived, never deleted.
/// </summary>
public sealed partial class Warehouse : AggregateRoot<WarehouseId>, ITenantOwned
{
    public static readonly Error IsArchived = Error.Conflict("inventory.warehouse_archived", "An archived store keeps its details; restore it first.");

    public static readonly Error QuarantineFixed = Error.Conflict("inventory.quarantine_kind_fixed", "A quarantine store stays one, and no other store becomes one.");

    public static readonly Error HasOpenTransfer = Error.Conflict(
        "inventory.warehouse_has_open_transfer", "Goods are to leave this store or to arrive: finish or cancel its transfers first.");

    public static readonly Error IsQuarantine = Error.Conflict("inventory.store_is_quarantine", "A quarantine store takes worn parts only: nothing is received into it or issued from it.");

    public static readonly Error NotQuarantine = Error.Conflict("inventory.worn_parts_need_quarantine", "Worn parts go to a quarantine store.");

    private Warehouse(WarehouseId id, WarehousePlace place, DateTimeOffset at)
        : base(id)
    {
        TenantId = place.Tenant;
        SiteId = place.SiteId;
        Status = WarehouseStatus.Active;
        CreatedAt = at;
        ChangedAt = at;
    }

    // EF Core
    private Warehouse()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public Guid SiteId { get; private set; }

    public string Name { get; private set; } = null!;

    /// <summary>The name without its capitals: unique in the company.</summary>
    public string NameKey { get; private set; } = null!;

    public WarehouseKind Kind { get; private set; }

    public WarehouseStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    /// <summary>The record version (PostgreSQL <c>xmin</c>): a form sends it back as <c>If-Match</c>.</summary>
    public uint Version { get; private set; }

    public WarehouseSheet Sheet => new() { Name = Name, Kind = Kind };

    public static Warehouse Create(TimeProvider clock, WarehousePlace place, WarehouseSheet sheet, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(sheet);
        var at = clock.GetUtcNow();
        var store = new Warehouse(EntityId.New<WarehouseId>(clock), place, at);
        store.Take(sheet);
        store.Raise(new WarehouseCreated(store.Id.Value, place.SiteId, sheet, actor) { OccurredAt = at });
        return store;
    }

    /// <summary>A new name or kind; false when it says what the store already says (no ledger entry).</summary>
    public Result<bool> Change(TimeProvider clock, WarehouseSheet sheet, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(sheet);
        if (Status == WarehouseStatus.Archived)
        {
            return IsArchived;
        }

        var before = Sheet;
        if (sheet == before)
        {
            return false;
        }

        if ((sheet.Kind == WarehouseKind.Quarantine) != (before.Kind == WarehouseKind.Quarantine))
        {
            return QuarantineFixed;
        }

        Take(sheet);
        ChangedAt = clock.GetUtcNow();
        Raise(new WarehouseChanged(Id.Value, before, sheet, actor) { OccurredAt = ChangedAt });
        return true;
    }

    /// <summary>Takes the store out of the list; false when it already is.</summary>
    public bool Archive(TimeProvider clock, string? actor) =>
        MoveTo(clock, WarehouseStatus.Archived, at => new WarehouseArchived(Id.Value, Name, actor) { OccurredAt = at });

    /// <summary>Brings an archived store back; false when it is not archived.</summary>
    public bool Restore(TimeProvider clock, string? actor) =>
        MoveTo(clock, WarehouseStatus.Active, at => new WarehouseRestored(Id.Value, Name, actor) { OccurredAt = at });

    private void Take(WarehouseSheet sheet)
    {
        Name = sheet.Name;
        NameKey = sheet.Name.ToUpperInvariant();
        Kind = sheet.Kind;
    }

    private bool MoveTo(TimeProvider clock, WarehouseStatus status, Func<DateTimeOffset, DomainEvent> happened)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status == status)
        {
            return false;
        }

        Status = status;
        ChangedAt = clock.GetUtcNow();
        Raise(happened(ChangedAt));
        return true;
    }
}
