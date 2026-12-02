using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Sales.Application;
using Karry.Modules.Sales.Domain;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Sales.Infrastructure;

/// <summary>A customer as the weighbridge desk keeps it (<c>@karry/offline</c> <c>CustomerRow</c>); basis <c>t</c> or <c>m3-loose</c>.</summary>
public sealed record CustomerSyncRow
{
    public required Guid Id { get; init; }

    public required string Code { get; init; }

    public required string LegalName { get; init; }

    public required string Basis { get; init; }

    /// <summary>Gets no ticket unless the site manager overrides it (RULE-WB-07): the desk warns before signing.</summary>
    public bool Blocked { get; init; }

    public string? BlockedReason { get; init; }
}

/// <summary>A product as the desk keeps it (<c>@karry/offline</c> <c>ProductRow</c>); <c>SaleUnit</c> is <c>t</c> or <c>m3-loose</c>.</summary>
public sealed record ProductSyncRow
{
    public required Guid Id { get; init; }

    public required string Code { get; init; }

    public required string Name { get; init; }

    public required string SaleUnit { get; init; }

    public Guid MaterialId { get; init; }
}

/// <summary>
/// A price list version of the desk's site (<c>@karry/offline</c> <c>PriceRow</c>): the site's (no customer) or a
/// customer's own, from <c>EffectiveFrom</c> on the company's day; unit prices per the product's sale unit.
/// </summary>
public sealed record PriceSyncRow
{
    public required Guid Id { get; init; }

    public Guid? CustomerId { get; init; }

    public required string Currency { get; init; }

    public required DateOnly EffectiveFrom { get; init; }

    public IReadOnlyList<PriceLine> Lines { get; init; } = [];
}

/// <summary>
/// What a ticket needs from Sales, for a weighbridge desk only (P3.5, ADR-0045 §4): the customers who may load at its
/// site (one moved off the site or a delta of another site's customer is a remove), the active products, and the
/// site's price versions in force today and later (whole at every pull: a version can be withdrawn). A field tablet
/// gets none of them; the desk shows prices only to someone who may read them (<c>sales.prices.unit-price</c>).
/// </summary>
internal sealed class DeskSalesSync(SalesDbContext db, ITenantDirectory tenants, ITenantContext tenant, TimeProvider clock) : ISyncSource
{
    public async Task<IReadOnlyList<SyncDelta>> ChangesAsync(SyncScope scope, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Role != DeviceRoles.Weighbridge)
        {
            return [];
        }

        var pull = new DeskPull(scope.SiteId, since);
        return
        [
            await CustomersAsync(pull, cancellationToken).ConfigureAwait(false),
            await ProductsAsync(pull, cancellationToken).ConfigureAwait(false),
            await PricesAsync(pull, cancellationToken).ConfigureAwait(false),
        ];
    }

    private async Task<SyncDelta> CustomersAsync(DeskPull pull, CancellationToken cancellationToken)
    {
        var (siteId, since) = pull;
        // The allowed sites are a JSON list: the company's customers are few, so the site is checked here.
        var customers = await db.Customers.AsNoTracking()
            .Where(c => since == null || c.ChangedAt >= since)
            .OrderBy(c => c.Code)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new SyncDelta(
            "customers",
            [.. customers.Where(c => c.MayLoadAt(siteId)).Select(CustomerRow)],
            since is null ? [] : [.. customers.Where(c => !c.MayLoadAt(siteId)).Select(c => c.Id.Value)]);
    }

    private async Task<SyncDelta> ProductsAsync(DeskPull pull, CancellationToken cancellationToken)
    {
        var since = pull.Since;
        var products = await db.Products.AsNoTracking()
            .Where(p => since == null ? p.Status == ProductStatus.Active : p.ChangedAt >= since)
            .OrderBy(p => p.Code)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new SyncDelta(
            "products",
            [.. products.Where(p => p.Status == ProductStatus.Active).Select(ProductRow)],
            [.. products.Where(p => p.Status != ProductStatus.Active).Select(p => p.Id.Value)]);
    }

    private async Task<SyncDelta> PricesAsync(DeskPull pull, CancellationToken cancellationToken)
    {
        var siteId = pull.SiteId;
        var company = tenant.Current ?? throw new InvalidOperationException("Sales needs a tenant.");
        var zone = (await tenants.FindAsync(company, cancellationToken).ConfigureAwait(false))?.TimeZone;
        var versions = await db.PriceLists.AsNoTracking()
            .Where(l => l.SiteId == siteId && l.Status == PriceListStatus.Active)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var kept = PriceRules.DeskVersions(versions, CompanyDays.DateOf(clock.GetUtcNow(), zone));
        return new SyncDelta("prices", [.. kept.Select(PriceRow)], [], Replace: true);
    }

    private static CustomerSyncRow CustomerRow(Customer customer) =>
        new()
        {
            Id = customer.Id.Value,
            Code = customer.Code,
            LegalName = customer.LegalName,
            Basis = CustomerRules.BasisCode(customer.Basis),
            Blocked = customer.Status == CustomerStatus.Blocked,
            BlockedReason = customer.BlockedReason,
        };

    private static ProductSyncRow ProductRow(Product product) =>
        new() { Id = product.Id.Value, Code = product.Code, Name = product.Name, SaleUnit = CustomerRules.BasisCode(product.SaleUnit), MaterialId = product.MaterialId };

    private static PriceSyncRow PriceRow(PriceList list) =>
        new() { Id = list.Id.Value, CustomerId = list.CustomerId, Currency = list.Currency, EffectiveFrom = list.EffectiveFrom, Lines = list.Lines };

    /// <summary>What a desk asks for: its site, and the changes since when (null: a snapshot).</summary>
    private readonly record struct DeskPull(Guid SiteId, DateTimeOffset? Since);
}
