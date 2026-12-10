using Karry.Modules.Fuel.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Fuel.Application;

/// <summary>Persistence port of fuel prices (append-only).</summary>
public interface IFuelPriceStore
{
    /// <summary>The latest month first, and within a month the latest entry first.</summary>
    Task<IReadOnlyList<FuelPrice>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Saves with its event.</summary>
    Task AddAsync(FuelPrice price, CancellationToken cancellationToken);
}

/// <summary>The company's fuel price per month (ADR-0053 §3), what the monthly report values saved litres at.</summary>
public sealed class FuelPriceOperations(IFuelPriceStore store, FuelCaller caller)
{
    public Task<IReadOnlyList<FuelPrice>> ListAsync(CancellationToken cancellationToken) => store.ListAsync(cancellationToken);

    public async Task<Result<FuelPrice>> SetAsync(PriceDraft draft, CancellationToken cancellationToken)
    {
        var price = FuelPrice.Set(caller.Clock, caller.Tenant, draft, caller.Subject);
        if (price.IsSuccess)
        {
            await store.AddAsync(price.Value, cancellationToken).ConfigureAwait(false);
        }

        return price;
    }
}
