using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Karry.Modules.Maintenance.Application;

/// <summary>The nightly look at every company whose plan has maintenance, one unit of work each (US-P4-MNT-07 AC3).</summary>
public sealed partial class RaisePreventiveWork(IServiceScopeFactory scopes, TimeProvider clock, ILogger<RaisePreventiveWork> logger)
{
    /// <summary>How many work orders were made, and in how many companies the run failed.</summary>
    public async Task<AlertRun> RunAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<TenantId> tenants;
        await using (var scope = scopes.CreateAsyncScope())
        {
            tenants = await scope.ServiceProvider.GetRequiredService<ITenantDirectory>().ListAsync(cancellationToken).ConfigureAwait(false);
        }

        var (made, failed) = (0, 0);
        foreach (var tenant in tenants)
        {
            try
            {
                made += await OfAsync(tenant, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                LogFailed(logger, ex, tenant.Value);
            }
        }

        return new AlertRun(made, failed);
    }

    private async Task<int> OfAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(tenant);
        var plan = await scope.ServiceProvider.GetRequiredService<IEntitlementResolver>().ResolveAsync(tenant, cancellationToken).ConfigureAwait(false);
        return plan.Features.Contains(Features.Maintenance)
            ? await scope.ServiceProvider.GetRequiredService<PreventiveWork>().RunAsync(clock, cancellationToken).ConfigureAwait(false)
            : 0;
    }

    [LoggerMessage(EventId = 7602, Level = LogLevel.Error, Message = "Making the preventive work orders of tenant {Tenant} failed")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid tenant);
}
