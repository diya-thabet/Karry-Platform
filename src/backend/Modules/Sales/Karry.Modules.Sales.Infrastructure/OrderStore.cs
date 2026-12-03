using Karry.Modules.Sales.Application;
using Karry.Modules.Sales.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Sales.Infrastructure;

internal sealed class OrderStore(SalesDbContext db) : ISalesOrderStore
{
    public Task<SalesOrder?> FindAsync(SalesOrderId id, CancellationToken cancellationToken) =>
        db.Orders.SingleOrDefaultAsync(o => o.Id == id, cancellationToken);

    public async Task<IReadOnlyList<SalesOrder>> ListAsync(OrderQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var orders = db.Orders.AsNoTracking();
        if (query.SiteId is { } site)
        {
            orders = orders.Where(o => o.Terms.SiteId == site);
        }

        if (query.CustomerId is { } customer)
        {
            orders = orders.Where(o => o.Terms.CustomerId == customer);
        }

        if (query.Status is { } status)
        {
            orders = orders.Where(o => o.Status == status);
        }

        return await orders.OrderByDescending(o => o.Terms.DeliverFrom).ThenByDescending(o => o.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> TrySaveAsync(SalesOrder order, CancellationToken cancellationToken)
    {
        if (db.Entry(order).State == EntityState.Detached)
        {
            db.Orders.Add(order);
        }

        return SalesSaving.TrySaveAsync(db, cancellationToken);
    }

    public Task<SalesSettings?> SettingsAsync(CancellationToken cancellationToken) => db.Settings.SingleOrDefaultAsync(cancellationToken);

    public Task<bool> TrySaveSettingsAsync(SalesSettings settings, CancellationToken cancellationToken)
    {
        if (db.Entry(settings).State == EntityState.Detached)
        {
            db.Settings.Add(settings);
        }

        return SalesSaving.TrySaveAsync(db, cancellationToken);
    }
}
