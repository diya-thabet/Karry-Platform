using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;
using NetTopologySuite.Geometries;

namespace Karry.Modules.Organization.Domain;

public readonly record struct SiteId(Guid Value) : IEntityId<SiteId>
{
    public static SiteId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>What a site is (US-P1-ORG-01 AC1).</summary>
public enum SiteType
{
    Quarry = 1,
    SandWashing = 2,
    Mine = 3,
    WarehouseOnly = 4,
    Workshop = 5,
}

public enum SiteStatus
{
    Active = 1,

    /// <summary>Out of use: kept with its history, out of the default lists and the usage meter; can be restored.</summary>
    Archived = 2,
}

/// <summary>A site's postal address; <c>Country</c> is ISO 3166-1 alpha-2.</summary>
public sealed record SiteAddress(string Line, string City, string? Region, string? PostalCode, string Country);

/// <summary>The site's details as stored in the ledger: plain values, the boundary as WKT.</summary>
public sealed record SiteSnapshot(
    string Code, string Name, string Type, SiteAddress Address, double Latitude, double Longitude, string? Boundary, string TimeZone, string? Currency);

[EventType("organization.site_created.v1")]
[AuditSubject("site", nameof(SiteId))]
public sealed record SiteCreated(Guid SiteId, SiteSnapshot Site, string? Actor) : DomainEvent;

[EventType("organization.site_changed.v1")]
[AuditSubject("site", nameof(SiteId))]
public sealed record SiteChanged(Guid SiteId, SiteSnapshot Before, SiteSnapshot After, string? Actor) : DomainEvent;

[EventType("organization.site_archived.v1")]
[AuditSubject("site", nameof(SiteId))]
public sealed record SiteArchived(Guid SiteId, string Code, string? Actor) : DomainEvent;

[EventType("organization.site_restored.v1")]
[AuditSubject("site", nameof(SiteId))]
public sealed record SiteRestored(Guid SiteId, string Code, string? Actor) : DomainEvent;

/// <summary>Validated site details: what <see cref="Site.Create"/> and <see cref="Site.Change"/> take.</summary>
public sealed record SiteDetails(
    string Code, string Name, SiteType Type, SiteAddress Address, Point Location, Polygon? Boundary, string TimeZone, string? Currency);

/// <summary>
/// A place where the company works (US-P1-ORG-01): quarry, sand washing, mine, warehouse or workshop. Tenant-owned
/// (RLS) and scoped by its own ID: a site role sees and manages only its sites (ADR-0022). Archived, never deleted.
/// </summary>
public sealed class Site : AggregateRoot<SiteId>, ITenantOwned, ISiteScoped
{
    private Site(SiteId id, TenantId tenantId, SiteDetails details, DateTimeOffset at)
        : base(id)
    {
        TenantId = tenantId;
        Apply(details);
        Status = SiteStatus.Active;
        CreatedAt = at;
        ChangedAt = at;
    }

    // EF Core
    private Site()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    Guid? ISiteScoped.SiteId => Id.Value;

    /// <summary>Short code, unique in the company for ever (archived sites keep theirs), e.g. "CAR-NORD".</summary>
    public string Code { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    public SiteType Type { get; private set; }

    public string AddressLine { get; private set; } = null!;

    public string City { get; private set; } = null!;

    public string? Region { get; private set; }

    public string? PostalCode { get; private set; }

    public string Country { get; private set; } = null!;

    /// <summary>The map pin, WGS 84 (SRID 4326): X is the longitude, Y the latitude.</summary>
    public Point Location { get; private set; } = null!;

    /// <summary>Optional outline, WGS 84 (SRID 4326).</summary>
    public Polygon? Boundary { get; private set; }

    /// <summary>IANA time zone of the site's clock (shifts, daily figures).</summary>
    public string TimeZone { get; private set; } = null!;

    /// <summary>Currency of the site when it differs from the company's.</summary>
    public string? Currency { get; private set; }

    public SiteStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    /// <summary>Changes with every saved change (the row's <c>xmin</c>): sent as <c>ETag</c>, expected back in <c>If-Match</c> (H-C1).</summary>
    public uint Version { get; private set; }

    public DateTimeOffset? ArchivedAt { get; private set; }

    public SiteAddress Address => new(AddressLine, City, Region, PostalCode, Country);

    public SiteDetails Details => new(Code, Name, Type, Address, Location, Boundary, TimeZone, Currency);

    public static Site Create(TimeProvider clock, TenantId tenant, SiteDetails details, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(details);
        var at = clock.GetUtcNow();
        var site = new Site(EntityId.New<SiteId>(clock), tenant, details, at);
        site.Raise(new SiteCreated(site.Id.Value, Snapshot(details), actor) { OccurredAt = at });
        return site;
    }

    /// <summary>New details; false when nothing changed (no ledger entry). The code never changes.</summary>
    public Result<bool> Change(TimeProvider clock, SiteDetails details, string? actor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(details);
        if (!string.Equals(details.Code, Code, StringComparison.Ordinal))
        {
            return Error.Validation("organization.site_code_fixed", "A site keeps its code; create a new site for a new code.");
        }

        var before = Snapshot(Details);
        var after = Snapshot(details);
        if (before == after)
        {
            return false;
        }

        Apply(details);
        ChangedAt = clock.GetUtcNow();
        Raise(new SiteChanged(Id.Value, before, after, actor) { OccurredAt = ChangedAt });
        return true;
    }

    /// <summary>Takes the site out of use; false when it already is.</summary>
    public bool Archive(TimeProvider clock, string? actor) =>
        Become(SiteStatus.Archived, clock, at => new SiteArchived(Id.Value, Code, actor) { OccurredAt = at });

    /// <summary>Puts an archived site back in use (the caller checks the site limit first); false when it is active.</summary>
    public bool Restore(TimeProvider clock, string? actor) =>
        Become(SiteStatus.Active, clock, at => new SiteRestored(Id.Value, Code, actor) { OccurredAt = at });

    private bool Become(SiteStatus status, TimeProvider clock, Func<DateTimeOffset, DomainEvent> change)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status == status)
        {
            return false;
        }

        Status = status;
        ChangedAt = clock.GetUtcNow();
        ArchivedAt = status == SiteStatus.Archived ? ChangedAt : null;
        Raise(change(ChangedAt));
        return true;
    }

    private static SiteSnapshot Snapshot(SiteDetails details) =>
        new(details.Code, details.Name, SiteRules.TypeCode(details.Type), details.Address, details.Location.Y, details.Location.X,
            details.Boundary?.AsText(), details.TimeZone, details.Currency);

    private void Apply(SiteDetails details)
    {
        Code = details.Code;
        Name = details.Name;
        Type = details.Type;
        AddressLine = details.Address.Line;
        City = details.Address.City;
        Region = details.Address.Region;
        PostalCode = details.Address.PostalCode;
        Country = details.Address.Country;
        Location = details.Location;
        Boundary = details.Boundary;
        TimeZone = details.TimeZone;
        Currency = details.Currency;
    }
}
