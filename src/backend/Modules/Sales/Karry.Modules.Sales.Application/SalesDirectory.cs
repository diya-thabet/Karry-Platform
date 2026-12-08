using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Sales.Contracts;
using Karry.Modules.Sales.Domain;

namespace Karry.Modules.Sales.Application;

/// <summary>Customers, products and orders for other modules (the weighbridge's tickets), in the caller's unit of work (RLS).</summary>
public sealed class SalesDirectory(ICustomerStore customers, IProductStore products, ISalesOrderStore orders, ITenantContext tenant) : ISalesDirectory
{
    public async Task<CustomerSummary?> CustomerAsync(Guid customerId, CancellationToken cancellationToken) =>
        await customers.FindAsync(new CustomerId(customerId), cancellationToken).ConfigureAwait(false) is { } customer
            ? new CustomerSummary(customer.Id.Value, customer.Code, customer.Status == CustomerStatus.Blocked, CustomerRules.BasisCode(customer.Basis))
            {
                LegalName = customer.LegalName,
                TaxId = customer.TaxId,
            }
            : null;

    public async Task<ProductSummary?> ProductAsync(Guid productId, CancellationToken cancellationToken) =>
        await products.FindAsync(new ProductId(productId), cancellationToken).ConfigureAwait(false) is { } product
            ? new ProductSummary(product.Id.Value, product.Name, product.MaterialId, CustomerRules.BasisCode(product.SaleUnit))
            : null;

    public async Task<OrderSummary?> OrderAsync(Guid orderId, CancellationToken cancellationToken)
    {
        if (await orders.FindAsync(new SalesOrderId(orderId), cancellationToken).ConfigureAwait(false) is not { } order)
        {
            return null;
        }

        var company = tenant.Current ?? throw new InvalidOperationException("Sales needs a tenant.");
        var settings = await orders.SettingsAsync(cancellationToken).ConfigureAwait(false) ?? SalesSettings.Defaults(company);
        var terms = order.Terms;
        return new OrderSummary
        {
            Id = order.Id.Value,
            CustomerId = terms.CustomerId,
            SiteId = terms.SiteId,
            ProductId = terms.ProductId,
            Unit = terms.Unit,
            Limit = settings.Limit(terms),
            Cancelled = order.Status == SalesOrderStatus.Cancelled,
        };
    }
}
