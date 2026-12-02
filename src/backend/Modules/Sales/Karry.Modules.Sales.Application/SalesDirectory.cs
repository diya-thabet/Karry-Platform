using Karry.Modules.Sales.Contracts;
using Karry.Modules.Sales.Domain;

namespace Karry.Modules.Sales.Application;

/// <summary>Customers and products for other modules (the weighbridge's tickets), in the caller's unit of work (RLS).</summary>
public sealed class SalesDirectory(ICustomerStore customers, IProductStore products) : ISalesDirectory
{
    public async Task<CustomerSummary?> CustomerAsync(Guid customerId, CancellationToken cancellationToken) =>
        await customers.FindAsync(new CustomerId(customerId), cancellationToken).ConfigureAwait(false) is { } customer
            ? new CustomerSummary(customer.Id.Value, customer.Code, customer.Status == CustomerStatus.Blocked, CustomerRules.BasisCode(customer.Basis))
            {
                LegalName = customer.LegalName,
            }
            : null;

    public async Task<ProductSummary?> ProductAsync(Guid productId, CancellationToken cancellationToken) =>
        await products.FindAsync(new ProductId(productId), cancellationToken).ConfigureAwait(false) is { } product
            ? new ProductSummary(product.Id.Value, product.Name, product.MaterialId, CustomerRules.BasisCode(product.SaleUnit))
            : null;
}
