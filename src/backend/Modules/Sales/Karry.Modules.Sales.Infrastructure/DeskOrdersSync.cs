using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Sales.Application;
using Karry.Modules.Sales.Domain;
using Karry.Modules.Weighbridge.Contracts;
using Karry.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Sales.Infrastructure;

/// <summary>
/// An open order of the desk's site as the desk keeps it (<c>@karry/offline</c> <c>OrderRow</c>): its parties, quantity
/// and unit (<c>t</c> or <c>m3-loose</c>), window, what its synced tickets delivered, and its limit (the quantity with
/// the company's tolerance) for the desk's warning.
/// </summary>
public sealed record OrderSyncRow
{
    public required Guid Id { get; init; }

    public required Guid CustomerId { get; init; }

    public required Guid ProductId { get; init; }

    public string? Reference { get; init; }

    public required decimal Quantity { get; init; }

    public required string Unit { get; init; }

    public required DateOnly DeliverFrom { get; init; }

    public required DateOnly DeliverTo { get; init; }

    public required decimal Delivered { get; init; }

    public required decimal Limit { get; init; }
}

/// <summary>
/// The open orders of a weighbridge desk's site (P3.6 slice 8, ADR-0051 §5), whole at every pull: their progress
/// changes with every ticket, not with the order, and a site has few open orders. A fulfilled or cancelled order leaves
/// the desk; a field tablet gets none.
/// </summary>
internal sealed class DeskOrdersSync(SalesDbContext db, IOrderProgress progress, ITenantContext tenant) : ISyncSource
{
    public async Task<IReadOnlyList<SyncDelta>> ChangesAsync(SyncScope scope, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Role != DeviceRoles.Weighbridge)
        {
            return [];
        }

        var orders = await db.Orders.AsNoTracking()
            .Where(o => o.Status == SalesOrderStatus.Open && o.Terms.SiteId == scope.SiteId)
            .OrderBy(o => o.Terms.DeliverFrom)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var company = tenant.Current ?? throw new InvalidOperationException("Sales needs a tenant.");
        var settings = await db.Settings.AsNoTracking().FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? SalesSettings.Defaults(company);
        var delivered = await progress.DeliveredAsync([.. orders.Select(o => o.Id.Value)], cancellationToken).ConfigureAwait(false);
        return [new SyncDelta("orders", [.. orders.Select(o => Row(o, delivered.GetValueOrDefault(o.Id.Value), settings))], [], Replace: true)];
    }

    private static OrderSyncRow Row(SalesOrder order, OrderDelivered? delivered, SalesSettings settings)
    {
        var terms = order.Terms;
        return new OrderSyncRow
        {
            Id = order.Id.Value,
            CustomerId = terms.CustomerId,
            ProductId = terms.ProductId,
            Reference = terms.Reference,
            Quantity = terms.Quantity,
            Unit = terms.Unit,
            DeliverFrom = terms.DeliverFrom,
            DeliverTo = terms.DeliverTo,
            Delivered = new OrderView(order, delivered, settings).DeliveredQuantity,
            Limit = settings.Limit(terms),
        };
    }
}
