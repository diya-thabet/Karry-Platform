using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Organization.Domain;

/// <summary>
/// A shift on a date, computed from the rules (ADR-0024): start and end as instants, the local date it starts on (an
/// instance belongs to its start date) and the time zone used.
/// </summary>
public sealed record ComputedShift
{
    public required DateOnly Date { get; init; }

    public required string Code { get; init; }

    public required string Name { get; init; }

    public required DateTimeOffset StartsAt { get; init; }

    public required DateTimeOffset EndsAt { get; init; }

    public required string TimeZone { get; init; }

    public TimeSpan Length => EndsAt - StartsAt;
}

/// <summary>
/// A stored shift instance of the next days (US-P1-ORG-02 AC3), written by the generator and synced to the field app
/// (P1.15). Unique by site, date and shift code; one that has started is never changed or removed.
/// </summary>
public sealed class ShiftInstance : ITenantOwned, ISiteScoped
{
    private ShiftInstance(Guid id, TenantId tenantId, SiteId siteId, ComputedShift shift)
    {
        Id = id;
        TenantId = tenantId;
        SiteId = siteId;
        Date = shift.Date;
        ShiftCode = shift.Code;
        Apply(shift);
    }

    // EF Core
    private ShiftInstance()
    {
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public SiteId SiteId { get; private set; }

    Guid? ISiteScoped.SiteId => SiteId.Value;

    public DateOnly Date { get; private set; }

    public string ShiftCode { get; private set; } = null!;

    public string ShiftName { get; private set; } = null!;

    public DateTimeOffset StartsAt { get; private set; }

    public DateTimeOffset EndsAt { get; private set; }

    public string TimeZone { get; private set; } = null!;

    public static ShiftInstance From(TimeProvider clock, TenantId tenant, SiteId site, ComputedShift shift)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(shift);
        return new(Guid.CreateVersion7(clock.GetUtcNow()), tenant, site, shift);
    }

    public bool Matches(ComputedShift shift)
    {
        ArgumentNullException.ThrowIfNull(shift);
        return ShiftName == shift.Name && StartsAt == shift.StartsAt && EndsAt == shift.EndsAt && TimeZone == shift.TimeZone;
    }

    public void Apply(ComputedShift shift)
    {
        ArgumentNullException.ThrowIfNull(shift);
        ShiftName = shift.Name;
        StartsAt = shift.StartsAt;
        EndsAt = shift.EndsAt;
        TimeZone = shift.TimeZone;
    }
}
