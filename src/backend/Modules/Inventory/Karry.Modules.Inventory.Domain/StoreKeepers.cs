using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Inventory.Domain;

/// <summary>The days a duty runs, both included; no last day while it goes on.</summary>
public readonly record struct DutyPeriod(DateOnly From, DateOnly? To)
{
    public static readonly Error Invalid = Error.Validation("inventory.keeper_dates_invalid", "A duty needs a first day, and a last day not before it.");

    public bool IsValid => From != default && From <= LastDay;

    public bool Overlaps(DutyPeriod other) => From <= other.LastDay && other.From <= LastDay;

    private DateOnly LastDay => To ?? DateOnly.MaxValue;
}

/// <summary>
/// Someone responsible for a store over a period (US-P5-INV-01 AC2). Named by user ID, so a person who only uses a
/// tablet can keep a store. Ended, never deleted: who answered for a store on a past day stays known.
/// </summary>
public sealed class StoreKeeper : ITenantOwned
{
    public static readonly Error Overlaps = Error.Conflict("inventory.keeper_overlaps", "This person already keeps this store during some of these days.");

    internal StoreKeeper(Guid id, Warehouse store, Guid userId, DutyPeriod period)
    {
        Id = id;
        TenantId = store.TenantId;
        WarehouseId = store.Id;
        UserId = userId;
        FromDay = period.From;
        ToDay = period.To;
    }

    // EF Core
    private StoreKeeper()
    {
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    public Guid UserId { get; private set; }

    public DateOnly FromDay { get; private set; }

    public DateOnly? ToDay { get; private set; }

    public DutyPeriod Period => new(FromDay, ToDay);

    /// <summary>Whether others of these keepers were on duty that day and this person was not.</summary>
    public static bool IsOutsider(IReadOnlyList<StoreKeeper> keepers, Guid person, DateOnly day)
    {
        ArgumentNullException.ThrowIfNull(keepers);
        var onDuty = keepers.Where(keeper => keeper.Period.Overlaps(new DutyPeriod(day, day))).ToList();
        return onDuty.Count > 0 && onDuty.TrueForAll(keeper => keeper.UserId != person);
    }

    internal void EndOn(DateOnly day) => ToDay = day;

    internal KeeperDuty Duty => new(Id, UserId, FromDay, ToDay);
}

/// <summary>A duty as the ledger records it.</summary>
public sealed record KeeperDuty(Guid DutyId, Guid UserId, DateOnly From, DateOnly? To);

/// <summary>The last day asked for a duty.</summary>
public sealed record DutyEnd(StoreKeeper Keeper, DateOnly LastDay);

[EventType("inventory.warehouse_keeper_assigned.v1")]
[AuditSubject("warehouse", nameof(WarehouseId))]
public sealed record WarehouseKeeperAssigned(Guid WarehouseId, KeeperDuty Duty, string? Actor) : DomainEvent;

[EventType("inventory.warehouse_keeper_ended.v1")]
[AuditSubject("warehouse", nameof(WarehouseId))]
public sealed record WarehouseKeeperEnded(Guid WarehouseId, KeeperDuty Duty, string? Actor) : DomainEvent;

/// <summary>
/// The store's duties. Each change also touches the store, so two people assigning at once cannot both pass the check
/// on overlapping days: the second save finds the store changed.
/// </summary>
public sealed partial class Warehouse
{
    public Result<StoreKeeper> Assign(TimeProvider clock, KeeperRequest request, IReadOnlyList<StoreKeeper> keepers, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(request);
        if (Status == WarehouseStatus.Archived)
        {
            return IsArchived;
        }

        var period = new DutyPeriod(request.From, request.To);
        if (!period.IsValid)
        {
            return DutyPeriod.Invalid;
        }

        if (Keeps(keepers, request.UserId, period, except: null))
        {
            return StoreKeeper.Overlaps;
        }

        var keeper = new StoreKeeper(Guid.CreateVersion7(clock.GetUtcNow()), this, request.UserId, period);
        ChangedAt = clock.GetUtcNow();
        Raise(new WarehouseKeeperAssigned(Id.Value, keeper.Duty, actor) { OccurredAt = ChangedAt });
        return keeper;
    }

    /// <summary>Sets or moves the last day of a duty; false when it already ends then.</summary>
    public Result<bool> EndDuty(TimeProvider clock, DutyEnd end, IReadOnlyList<StoreKeeper> keepers, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(end);
        if (Status == WarehouseStatus.Archived)
        {
            return IsArchived;
        }

        var period = new DutyPeriod(end.Keeper.FromDay, end.LastDay);
        if (!period.IsValid)
        {
            return DutyPeriod.Invalid;
        }

        if (end.Keeper.ToDay == end.LastDay)
        {
            return false;
        }

        if (Keeps(keepers, end.Keeper.UserId, period, except: end.Keeper.Id))
        {
            return StoreKeeper.Overlaps;
        }

        end.Keeper.EndOn(end.LastDay);
        ChangedAt = clock.GetUtcNow();
        Raise(new WarehouseKeeperEnded(Id.Value, end.Keeper.Duty, actor) { OccurredAt = ChangedAt });
        return true;
    }

    private static bool Keeps(IReadOnlyList<StoreKeeper> keepers, Guid userId, DutyPeriod period, Guid? except) =>
        keepers.Any(k => k.UserId == userId && k.Id != except && k.Period.Overlaps(period));
}

/// <summary>Who is to keep a store, from a day, to a last day when it is known.</summary>
public sealed record KeeperRequest(Guid UserId, DateOnly From, DateOnly? To);
