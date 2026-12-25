using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Domain;

public readonly record struct ComponentTypeId(Guid Value) : IEntityId<ComponentTypeId>
{
    public static ComponentTypeId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

public enum ComponentStatus
{
    Active = 1,

    /// <summary>No longer followed: kept with its history, out of the default list, its name still taken.</summary>
    Archived = 2,
}

[EventType("maintenance.component_type_created.v1")]
[AuditSubject("component_type", nameof(ComponentTypeId))]
public sealed record ComponentTypeCreated(Guid ComponentTypeId, ComponentSheet Sheet, string? Actor) : DomainEvent;

[EventType("maintenance.component_type_changed.v1")]
[AuditSubject("component_type", nameof(ComponentTypeId))]
public sealed record ComponentTypeChanged(Guid ComponentTypeId, ComponentSheet Before, ComponentSheet After, string? Actor) : DomainEvent;

[EventType("maintenance.component_type_archived.v1")]
[AuditSubject("component_type", nameof(ComponentTypeId))]
public sealed record ComponentTypeArchived(Guid ComponentTypeId, string Name, string? Actor) : DomainEvent;

[EventType("maintenance.component_type_restored.v1")]
[AuditSubject("component_type", nameof(ComponentTypeId))]
public sealed record ComponentTypeRestored(Guid ComponentTypeId, string Name, string? Actor) : DomainEvent;

/// <summary>
/// A part the company follows (US-P4-MNT-01): what wears, on which machines, how long it lasts and how long it takes to
/// get one. Tenant-owned (RLS), the same for every site. Archived, never deleted.
/// </summary>
public sealed class ComponentType : AggregateRoot<ComponentTypeId>, ITenantOwned
{
    public static readonly Error Archived = Error.Conflict("maintenance.component_archived", "An archived part keeps its sheet; restore it first.");

    private ComponentType(ComponentTypeId id, TenantId tenantId, ComponentSheet sheet, DateTimeOffset at)
        : base(id)
    {
        TenantId = tenantId;
        Sheet = sheet;
        NameKey = KeyOf(sheet.Name);
        Status = ComponentStatus.Active;
        CreatedAt = at;
        ChangedAt = at;
    }

    // EF Core
    private ComponentType()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public ComponentSheet Sheet { get; private set; } = null!;

    /// <summary>
    /// The library part this one was taken from, whatever the company calls it; null when the company described it
    /// itself. One part per key.
    /// </summary>
    public string? LibraryKey { get; private set; }

    /// <summary>The name without its capitals: unique in the company.</summary>
    public string NameKey { get; private set; } = null!;

    public ComponentStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    public DateTimeOffset? ArchivedAt { get; private set; }

    /// <summary>The record version (PostgreSQL <c>xmin</c>): changes with every save; a form sends it back as <c>If-Match</c> (H-C1).</summary>
    public uint Version { get; private set; }

    public static string KeyOf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.ToUpperInvariant();
    }

    public static ComponentType Create(TimeProvider clock, TenantId tenant, ComponentDraft draft, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(draft);
        var (sheet, libraryKey) = draft;
        var at = clock.GetUtcNow();
        var part = new ComponentType(EntityId.New<ComponentTypeId>(clock), tenant, sheet, at) { LibraryKey = libraryKey };
        part.Raise(new ComponentTypeCreated(part.Id.Value, sheet, actor) { OccurredAt = at });
        return part;
    }

    /// <summary>A new sheet; false when it says what the part already says (no ledger entry).</summary>
    public Result<bool> Change(TimeProvider clock, ComponentSheet sheet, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(sheet);
        if (Status == ComponentStatus.Archived)
        {
            return Archived;
        }

        var before = Sheet;
        if (sheet.SaysTheSameAs(before))
        {
            return false;
        }

        Sheet = sheet;
        NameKey = KeyOf(sheet.Name);
        ChangedAt = clock.GetUtcNow();
        Raise(new ComponentTypeChanged(Id.Value, before, sheet, actor) { OccurredAt = ChangedAt });
        return true;
    }

    /// <summary>Takes the part out of the list; false when it already is.</summary>
    public bool Archive(TimeProvider clock, string? actor) =>
        MoveTo(clock, ComponentStatus.Archived, at => new ComponentTypeArchived(Id.Value, Sheet.Name, actor) { OccurredAt = at });

    /// <summary>Puts an archived part back; false when it is active.</summary>
    public bool Restore(TimeProvider clock, string? actor) =>
        MoveTo(clock, ComponentStatus.Active, at => new ComponentTypeRestored(Id.Value, Sheet.Name, actor) { OccurredAt = at });

    private bool MoveTo(TimeProvider clock, ComponentStatus status, Func<DateTimeOffset, DomainEvent> happened)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status == status)
        {
            return false;
        }

        Status = status;
        ChangedAt = clock.GetUtcNow();
        ArchivedAt = status == ComponentStatus.Archived ? ChangedAt : null;
        Raise(happened(ChangedAt));
        return true;
    }
}
