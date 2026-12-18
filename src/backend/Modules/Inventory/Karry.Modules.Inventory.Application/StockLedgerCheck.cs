using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Karry.Modules.Inventory.Application;

/// <summary>Where the stock of one item in one store does not match the ledger it is the sum of (ADR-0057 §14).</summary>
public sealed record StockDifference(string Kind, Guid WarehouseId, Guid ItemId, decimal Expected, decimal Actual);

/// <summary>Reads what a company's stock says against its entries; nothing is written.</summary>
public interface IStockAudit
{
    Task<IReadOnlyList<StockDifference>> DifferencesAsync(CancellationToken cancellationToken);
}

/// <summary>What a check found, company by company, and for how many it could not be run.</summary>
public sealed record StockCheckRun(IReadOnlyDictionary<Guid, IReadOnlyList<StockDifference>> Found, int Failed);

/// <summary>
/// Every night, company by company: balances, lots, serial numbers and placements against the entries of the ledger.
/// A difference is logged as an error; it is for a person to look into, never repaired here.
/// </summary>
public sealed partial class StockLedgerCheck(IServiceScopeFactory scopes, ILogger<StockLedgerCheck> logger)
{
    public async Task<StockCheckRun> RunAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<TenantId> tenants;
        await using (var scope = scopes.CreateAsyncScope())
        {
            tenants = await scope.ServiceProvider.GetRequiredService<ITenantDirectory>().ListAsync(cancellationToken).ConfigureAwait(false);
        }

        var found = new Dictionary<Guid, IReadOnlyList<StockDifference>>();
        var failed = 0;
        foreach (var tenant in tenants)
        {
            try
            {
                if (await OfAsync(tenant, cancellationToken).ConfigureAwait(false) is { Count: > 0 } differences)
                {
                    found[tenant.Value] = differences;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                LogFailed(logger, ex, tenant.Value);
            }
        }

        return new StockCheckRun(found, failed);
    }

    private async Task<IReadOnlyList<StockDifference>> OfAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(tenant);
        var plan = await scope.ServiceProvider.GetRequiredService<IEntitlementResolver>().ResolveAsync(tenant, cancellationToken).ConfigureAwait(false);
        if (!plan.Features.Contains(Features.Inventory))
        {
            return [];
        }

        var differences = await scope.ServiceProvider.GetRequiredService<IStockAudit>().DifferencesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var difference in differences)
        {
            LogDifference(logger, tenant.Value, difference.Kind, (difference.WarehouseId, difference.ItemId), (difference.Expected, difference.Actual));
        }

        return differences;
    }

    [LoggerMessage(EventId = 5701, Level = LogLevel.Error, Message = "Stock of tenant {Tenant} differs from its ledger ({Kind}) in {Place}: expected {Figures}")]
    private static partial void LogDifference(ILogger logger, Guid tenant, string kind, (Guid Warehouse, Guid Item) place, (decimal Expected, decimal Actual) figures);

    [LoggerMessage(EventId = 5702, Level = LogLevel.Error, Message = "Checking the stock of tenant {Tenant} against its ledger failed")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid tenant);
}
