using System.Collections.Frozen;

namespace Karry.BuildingBlocks.Authorization;

/// <summary>Where a permission applies: everywhere, or some sites and warehouses. Empty = not granted.</summary>
public sealed class ScopeSet
{
    public static readonly ScopeSet None = new(false, FrozenSet<Guid>.Empty, FrozenSet<Guid>.Empty);

    public static readonly ScopeSet Everywhere = new(true, FrozenSet<Guid>.Empty, FrozenSet<Guid>.Empty);

    private ScopeSet(bool tenantWide, IReadOnlySet<Guid> sites, IReadOnlySet<Guid> warehouses)
    {
        TenantWide = tenantWide;
        Sites = sites;
        Warehouses = warehouses;
    }

    /// <summary>Every site and warehouse of the company, present and future.</summary>
    public bool TenantWide { get; }

    public IReadOnlySet<Guid> Sites { get; }

    /// <summary>Warehouses granted one by one (warehouses of <see cref="Sites"/> are covered as well).</summary>
    public IReadOnlySet<Guid> Warehouses { get; }

    public bool IsEmpty => !TenantWide && Sites.Count == 0 && Warehouses.Count == 0;

    public bool CoversSite(Guid siteId) => TenantWide || Sites.Contains(siteId);

    public bool CoversWarehouse(Guid warehouseId, Guid siteOfWarehouse) =>
        TenantWide || Warehouses.Contains(warehouseId) || Sites.Contains(siteOfWarehouse);

    internal static ScopeSet Of(IEnumerable<Guid> sites, IEnumerable<Guid> warehouses)
    {
        var siteSet = sites.ToFrozenSet();
        var warehouseSet = warehouses.ToFrozenSet();
        return siteSet.Count == 0 && warehouseSet.Count == 0 ? None : new ScopeSet(false, siteSet, warehouseSet);
    }
}
