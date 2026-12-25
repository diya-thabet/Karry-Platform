using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Weighbridge.Domain;

public readonly record struct HaulerId(Guid Value) : IEntityId<HaulerId>
{
    public static HaulerId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

public enum RecordStatus
{
    Active = 1,

    /// <summary>No longer in use: kept for the tickets that name it, out of the default lists.</summary>
    Archived = 2,
}

[EventType("weighbridge.hauler_created.v1")]
[AuditSubject("hauler", nameof(HaulerId))]
public sealed record HaulerCreated(Guid HaulerId, string Name, string? Phone, string? Actor) : DomainEvent;

[EventType("weighbridge.hauler_changed.v1")]
[AuditSubject("hauler", nameof(HaulerId))]
public sealed record HaulerChanged(Guid HaulerId, string Name, string? Phone, string Status, string? Actor) : DomainEvent;

/// <summary>A hauler's name (checked) and phone (optional).</summary>
public sealed record HaulerContact(string Name, string? Phone);

/// <summary>A haulage company whose trucks cross the scale (US-P3-SAL-04 AC1). Tenant-owned; archived, never deleted.</summary>
public sealed class Hauler : AggregateRoot<HaulerId>, ITenantOwned
{
    private Hauler(HaulerId id)
        : base(id)
    {
    }

    // EF Core
    private Hauler()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public string Name { get; private set; } = null!;

    /// <summary>The name without case, spaces or punctuation: unique in the company ("Trans-Nord" = "TRANS NORD").</summary>
    public string NameKey { get; private set; } = null!;

    public string? Phone { get; private set; }

    public RecordStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    public uint Version { get; private set; }

    public static Hauler Create(TimeProvider clock, TenantId tenant, HaulerContact contact, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(contact);
        var at = clock.GetUtcNow();
        var hauler = new Hauler(EntityId.New<HaulerId>(clock))
        {
            TenantId = tenant,
            Name = contact.Name,
            NameKey = TruckRules.Key(contact.Name),
            Phone = contact.Phone,
            Status = RecordStatus.Active,
            CreatedAt = at,
            ChangedAt = at,
        };
        hauler.Raise(new HaulerCreated(hauler.Id.Value, contact.Name, contact.Phone, actor) { OccurredAt = at });
        return hauler;
    }

    /// <summary>New name, phone and status; false when nothing changed.</summary>
    public bool Change(TimeProvider clock, HaulerContact contact, RecordStatus status, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(contact);
        var (name, phone) = contact;
        if ((Name, Phone, Status) == (name, phone, status))
        {
            return false;
        }

        Name = name;
        NameKey = TruckRules.Key(name);
        Phone = phone;
        Status = status;
        ChangedAt = clock.GetUtcNow();
        Raise(new HaulerChanged(Id.Value, name, phone, status.ToString().ToLowerInvariant(), actor) { OccurredAt = ChangedAt });
        return true;
    }
}
