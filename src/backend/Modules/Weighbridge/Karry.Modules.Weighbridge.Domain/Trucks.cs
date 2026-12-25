using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Weighbridge.Domain;

public readonly record struct TruckId(Guid Value) : IEntityId<TruckId>
{
    public static TruckId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>How a registered tare was obtained (US-P3-SAL-04 AC1).</summary>
public enum TareMethod
{
    /// <summary>Weighed empty on this company's weighbridge.</summary>
    Weighed = 1,

    /// <summary>From the registration document or the manufacturer.</summary>
    Declared = 2,
}

public enum TruckStatus
{
    Active = 1,

    /// <summary>Created at the desk for a plate nobody knew (US-P3-SAL-04 AC2): usable, flagged until someone verifies it.</summary>
    Unverified = 2,

    Archived = 3,
}

/// <summary>The truck's registered empty weight in kg, the day it was established and how (explicit unit: kg).</summary>
public sealed record RegisteredTare(decimal Kg, DateOnly On, TareMethod Method);

/// <summary>What a truck is, as entered and as stored in the ledger. Masses in kg.</summary>
public sealed record TruckDetails(Guid? HaulerId, RegisteredTare? Tare, decimal? MaxPayloadKg, string? Axles);

[EventType("weighbridge.truck_created.v1")]
[AuditSubject("truck", nameof(TruckId))]
public sealed record TruckCreated(Guid TruckId, string Plate, TruckDetails Truck, string Status, string? Actor) : DomainEvent;

[EventType("weighbridge.truck_changed.v1")]
[AuditSubject("truck", nameof(TruckId))]
public sealed record TruckChanged(Guid TruckId, string Plate, TruckDetails Before, TruckDetails After, string? Actor) : DomainEvent;

[EventType("weighbridge.truck_verified.v1")]
[AuditSubject("truck", nameof(TruckId))]
public sealed record TruckVerified(Guid TruckId, string Plate, string? Actor) : DomainEvent;

[EventType("weighbridge.truck_archived.v1")]
[AuditSubject("truck", nameof(TruckId))]
public sealed record TruckArchived(Guid TruckId, string Plate, string? Actor) : DomainEvent;

[EventType("weighbridge.truck_restored.v1")]
[AuditSubject("truck", nameof(TruckId))]
public sealed record TruckRestored(Guid TruckId, string Plate, string? Actor) : DomainEvent;

/// <summary>A truck to register: its plate (as people write it) and its details.</summary>
public sealed record NewTruck(string Plate, TruckDetails Details);

/// <summary>A plate nobody knew, seen at the desk, and the hauler named there (if any).</summary>
public sealed record SeenTruck(string Plate, Guid? HaulerId);

/// <summary>
/// A truck that crosses the scale (US-P3-SAL-04, ADR-0042): found by its plate at the desk, its registered tare compared
/// with weighed tares (RULE-WB-01) and its legal payload with nets (RULE-WB-02). Tenant-owned; never deleted.
/// </summary>
public sealed class Truck : AggregateRoot<TruckId>, ITenantOwned
{
    private Truck(TruckId id)
        : base(id)
    {
    }

    // EF Core
    private Truck()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    /// <summary>The plate as people write it (capitals, single spaces), e.g. "123 TU 4567".</summary>
    public string Plate { get; private set; } = null!;

    /// <summary>The plate with only letters and digits, upper case: unique in the company, what the desk searches (TC-P3-WB-016).</summary>
    public string PlateKey { get; private set; } = null!;

    public Guid? HaulerId { get; private set; }

    public decimal? TareKg { get; private set; }

    public DateOnly? TareOn { get; private set; }

    public TareMethod? TareMethod { get; private set; }

    public decimal? MaxPayloadKg { get; private set; }

    /// <summary>Axle configuration, e.g. "2", "3" or "2+3" (tractor + trailer).</summary>
    public string? Axles { get; private set; }

    public TruckStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    public uint Version { get; private set; }

    public RegisteredTare? Tare => (TareKg, TareOn, TareMethod) is ({ } kg, { } on, { } method) ? new RegisteredTare(kg, on, method) : null;

    public TruckDetails Details => new(HaulerId, Tare, MaxPayloadKg, Axles);

    /// <summary>A truck registered with its details (portal, import): active at once.</summary>
    public static Truck Register(TimeProvider clock, TenantId tenant, NewTruck truck, string? actor) =>
        Create(clock, tenant, truck, new Creation(TruckStatus.Active, actor));

    /// <summary>A plate nobody knew, created at the desk so the truck can be weighed (US-P3-SAL-04 AC2): unverified.</summary>
    public static Truck CreateUnknown(TimeProvider clock, TenantId tenant, SeenTruck seen, string? actor)
    {
        ArgumentNullException.ThrowIfNull(seen);
        return Create(clock, tenant, new NewTruck(seen.Plate, new TruckDetails(seen.HaulerId, null, null, null)), new Creation(TruckStatus.Unverified, actor));
    }

    /// <summary>How a truck comes in: its first status, and who created it.</summary>
    private readonly record struct Creation(TruckStatus Status, string? Actor);

    private static Truck Create(TimeProvider clock, TenantId tenant, NewTruck created, Creation how)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(created);
        ArgumentNullException.ThrowIfNull(created.Details);
        var at = clock.GetUtcNow();
        var truck = new Truck(EntityId.New<TruckId>(clock))
        {
            TenantId = tenant,
            Plate = created.Plate,
            PlateKey = TruckRules.Key(created.Plate),
            Status = how.Status,
            CreatedAt = at,
            ChangedAt = at,
        };
        truck.Apply(created.Details);
        truck.Raise(new TruckCreated(truck.Id.Value, created.Plate, created.Details, how.Status.ToString().ToLowerInvariant(), how.Actor) { OccurredAt = at });
        return truck;
    }

    /// <summary>New details; false when nothing changed. The plate never changes (a new plate is a new truck).</summary>
    public bool Change(TimeProvider clock, TruckDetails details, string? actor)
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
        Raise(new TruckChanged(Id.Value, Plate, before, details, actor) { OccurredAt = ChangedAt });
        return true;
    }

    /// <summary>Someone checked an unverified truck (its review flag closes); false when it was not unverified.</summary>
    public bool Verify(TimeProvider clock, string? actor) =>
        Transition(clock, Status == TruckStatus.Unverified, TruckStatus.Active, at => new TruckVerified(Id.Value, Plate, actor) { OccurredAt = at });

    public bool Archive(TimeProvider clock, string? actor) =>
        Transition(clock, Status != TruckStatus.Archived, TruckStatus.Archived, at => new TruckArchived(Id.Value, Plate, actor) { OccurredAt = at });

    /// <summary>Back in use; an archived truck comes back active (it was in use before, so it was known).</summary>
    public bool Restore(TimeProvider clock, string? actor) =>
        Transition(clock, Status == TruckStatus.Archived, TruckStatus.Active, at => new TruckRestored(Id.Value, Plate, actor) { OccurredAt = at });

    /// <summary>Moves to <paramref name="status"/> and raises what happened, when the move is <paramref name="allowed"/>; false otherwise.</summary>
    private bool Transition(TimeProvider clock, bool allowed, TruckStatus status, Func<DateTimeOffset, DomainEvent> happened)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (!allowed)
        {
            return false;
        }

        Status = status;
        ChangedAt = clock.GetUtcNow();
        Raise(happened(ChangedAt));
        return true;
    }

    private void Apply(TruckDetails details)
    {
        HaulerId = details.HaulerId;
        TareKg = details.Tare?.Kg;
        TareOn = details.Tare?.On;
        TareMethod = details.Tare?.Method;
        MaxPayloadKg = details.MaxPayloadKg;
        Axles = details.Axles;
    }
}
