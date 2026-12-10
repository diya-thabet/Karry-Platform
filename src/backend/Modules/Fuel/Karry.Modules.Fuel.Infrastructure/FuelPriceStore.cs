using Karry.Modules.Fuel.Application;
using Karry.Modules.Fuel.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Fuel.Infrastructure;

internal sealed class FuelPriceStore(FuelDbContext db) : IFuelPriceStore
{
    public async Task<IReadOnlyList<FuelPrice>> ListAsync(CancellationToken cancellationToken) =>
        await db.Prices.AsNoTracking().OrderByDescending(p => p.Month).ThenByDescending(p => p.SetAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task AddAsync(FuelPrice price, CancellationToken cancellationToken)
    {
        db.Prices.Add(price);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
