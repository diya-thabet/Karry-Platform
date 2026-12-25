using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Organization.Domain;

/// <summary>
/// One shift of a pattern (US-P1-ORG-02 AC1): a wall-clock start and end on the site's clock and the weekdays it runs.
/// When the end is not after the start, the shift ends the next day ("18:00–06:00"); equal times mean 24 hours.
/// </summary>
public sealed record ShiftDefinition(string Code, string Name, TimeOnly Start, TimeOnly End, IReadOnlyList<DayOfWeek> Days);

/// <summary>What follows from a shift's definition.</summary>
public static class ShiftDefinitions
{
    /// <summary>Length on the wall clock; the real length of an instance comes from its instants (ADR-0024).</summary>
    public static TimeSpan WallLength(this ShiftDefinition shift)
    {
        ArgumentNullException.ThrowIfNull(shift);
        return shift.End > shift.Start ? shift.End - shift.Start : TimeSpan.FromDays(1) - (shift.Start - shift.End);
    }

    public static bool RunsOn(this ShiftDefinition shift, DayOfWeek day)
    {
        ArgumentNullException.ThrowIfNull(shift);
        return shift.Days.Contains(day);
    }
}

public readonly record struct ShiftPatternId(Guid Value) : IEntityId<ShiftPatternId>
{
    public static ShiftPatternId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

public readonly record struct NonWorkingDayId(Guid Value) : IEntityId<NonWorkingDayId>
{
    public static NonWorkingDayId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>Why a site does not work on a day (US-P1-ORG-02 AC2).</summary>
public enum NonWorkingDayKind
{
    PublicHoliday = 1,
    Closure = 2,
    Other = 3,
}

/// <summary>A shift as stored in the ledger: plain values, times as "HH:mm", days as "mon".."sun".</summary>
public sealed record ShiftSnapshot(string Code, string Name, string Start, string End, IReadOnlyList<string> Days);

[EventType("organization.shift_pattern_set.v1")]
[AuditSubject("site", nameof(SiteId))]
public sealed record ShiftPatternSet(
    Guid SiteId, DateOnly EffectiveFrom, IReadOnlyList<ShiftSnapshot>? Before, IReadOnlyList<ShiftSnapshot> After, string? Actor) : DomainEvent;

[EventType("organization.shift_pattern_removed.v1")]
[AuditSubject("site", nameof(SiteId))]
public sealed record ShiftPatternRemoved(Guid SiteId, DateOnly EffectiveFrom, IReadOnlyList<ShiftSnapshot> Shifts, string? Actor) : DomainEvent;

[EventType("organization.non_working_day_set.v1")]
[AuditSubject("site", nameof(SiteId))]
public sealed record NonWorkingDaySet(Guid SiteId, DateOnly Date, string Kind, string Name, string? Actor) : DomainEvent;

[EventType("organization.non_working_day_removed.v1")]
[AuditSubject("site", nameof(SiteId))]
public sealed record NonWorkingDayRemoved(Guid SiteId, DateOnly Date, string Kind, string Name, string? Actor) : DomainEvent;

/// <summary>The site a pattern version or a non-working day belongs to, and its company.</summary>
public readonly record struct ShiftSite(TenantId Tenant, SiteId Site);

/// <summary>A pattern version: the first local date (site clock) it applies to, and its shifts.</summary>
public sealed record PatternVersion(DateOnly EffectiveFrom, IReadOnlyList<ShiftDefinition> Shifts);

/// <summary>A day off: the date, why (holiday, closure, other) and its name.</summary>
public sealed record DayOff(DateOnly Date, NonWorkingDayKind Kind, string Name);

/// <summary>
/// One version of a site's shift pattern (US-P1-ORG-02 AC1, ADR-0024): the shifts that run from <see cref="EffectiveFrom"/>
/// until the next version. A version that has taken effect is never changed, so past instances are never rewritten.
/// </summary>
public sealed class ShiftPattern : AggregateRoot<ShiftPatternId>, ITenantOwned, ISiteScoped
{
    private ShiftPattern(ShiftPatternId id)
        : base(id)
    {
    }

    // EF Core
    private ShiftPattern()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public SiteId SiteId { get; private set; }

    Guid? ISiteScoped.SiteId => SiteId.Value;

    /// <summary>First local date (site clock) the version applies to.</summary>
    public DateOnly EffectiveFrom { get; private set; }

    public IReadOnlyList<ShiftDefinition> Shifts { get; private set; } = [];

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    public static ShiftPattern Create(TimeProvider clock, ShiftSite site, PatternVersion version, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(version.Shifts);
        var at = clock.GetUtcNow();
        var pattern = new ShiftPattern(EntityId.New<ShiftPatternId>(clock))
        {
            TenantId = site.Tenant,
            SiteId = site.Site,
            EffectiveFrom = version.EffectiveFrom,
            Shifts = version.Shifts,
            CreatedAt = at,
            ChangedAt = at,
        };
        pattern.Raise(new ShiftPatternSet(site.Site.Value, version.EffectiveFrom, null, ShiftRules.Snapshot(version.Shifts), actor) { OccurredAt = at });
        return pattern;
    }

    /// <summary>New shifts for a version not yet in effect; false when nothing changed (no ledger entry).</summary>
    public bool Change(TimeProvider clock, IReadOnlyList<ShiftDefinition> shifts, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(shifts);
        var before = ShiftRules.Snapshot(Shifts);
        var after = ShiftRules.Snapshot(shifts);
        if (before.SequenceEqual(after, ShiftRules.SnapshotComparer))
        {
            return false;
        }

        var at = clock.GetUtcNow();
        Shifts = shifts;
        ChangedAt = at;
        Raise(new ShiftPatternSet(SiteId.Value, EffectiveFrom, before, after, actor) { OccurredAt = at });
        return true;
    }

    /// <summary>Records the removal of a version not yet in effect (the store deletes it).</summary>
    public void Remove(TimeProvider clock, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        Raise(new ShiftPatternRemoved(SiteId.Value, EffectiveFrom, ShiftRules.Snapshot(Shifts), actor) { OccurredAt = clock.GetUtcNow() });
    }
}

/// <summary>A day a site does not work (US-P1-ORG-02 AC2): no shift starts on it. Read later by the weather engine.</summary>
public sealed class NonWorkingDay : AggregateRoot<NonWorkingDayId>, ITenantOwned, ISiteScoped
{
    private NonWorkingDay(NonWorkingDayId id)
        : base(id)
    {
    }

    // EF Core
    private NonWorkingDay()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public SiteId SiteId { get; private set; }

    Guid? ISiteScoped.SiteId => SiteId.Value;

    public DateOnly Date { get; private set; }

    public NonWorkingDayKind Kind { get; private set; }

    public string Name { get; private set; } = null!;

    public DateTimeOffset ChangedAt { get; private set; }

    public static NonWorkingDay Create(TimeProvider clock, ShiftSite site, DayOff off, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(off);
        var at = clock.GetUtcNow();
        var day = new NonWorkingDay(EntityId.New<NonWorkingDayId>(clock))
        {
            TenantId = site.Tenant,
            SiteId = site.Site,
            Date = off.Date,
            Kind = off.Kind,
            Name = off.Name,
            ChangedAt = at,
        };
        day.Raise(new NonWorkingDaySet(site.Site.Value, off.Date, ShiftRules.KindCode(off.Kind), off.Name, actor) { OccurredAt = at });
        return day;
    }

    /// <summary>A new kind or name; false when nothing changed (no ledger entry).</summary>
    public bool Change(TimeProvider clock, NonWorkingDayKind kind, string name, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (kind == Kind && string.Equals(name, Name, StringComparison.Ordinal))
        {
            return false;
        }

        var at = clock.GetUtcNow();
        Kind = kind;
        Name = name;
        ChangedAt = at;
        Raise(new NonWorkingDaySet(SiteId.Value, Date, ShiftRules.KindCode(kind), name, actor) { OccurredAt = at });
        return true;
    }

    /// <summary>Records the removal (the store deletes it).</summary>
    public void Remove(TimeProvider clock, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        Raise(new NonWorkingDayRemoved(SiteId.Value, Date, ShiftRules.KindCode(Kind), Name, actor) { OccurredAt = clock.GetUtcNow() });
    }
}
