using Karry.BuildingBlocks.Authorization;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Weighbridge.Application;

/// <summary>
/// A demo company's trucks for its weighbridge desk (P3.5 slice 9a), registered with their tare and legal payload. For
/// local and demo environments only (the host refuses <c>seed-demo</c> in production); through the same operations as the
/// API, as its Tenant Admin (<see cref="DemoCaller"/>), each truck in its own scope as each API request is (a truck's save
/// and its integrity flags share one transaction per scope). Idempotent: a company that already has a truck is left as it is.
/// </summary>
public sealed class DemoTrucksSeeder(IServiceScopeFactory scopes)
{
    public async Task<int> SeedAsync(TenantId tenant, IReadOnlyList<TruckInput> demo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(demo);
        await using (var scope = Scope(tenant))
        {
            var existing = await scope.ServiceProvider.GetRequiredService<TruckOperations>().SearchAsync(plate: null, status: null, haulerId: null, cancellationToken).ConfigureAwait(false);
            if (existing.Value.Count > 0)
            {
                return 0;
            }
        }

        foreach (var truck in demo)
        {
            await using var scope = Scope(tenant);
            Registered(await scope.ServiceProvider.GetRequiredService<TruckOperations>().RegisterAsync(truck, cancellationToken).ConfigureAwait(false), truck.Plate);
        }

        return demo.Count;
    }

    private AsyncServiceScope Scope(TenantId tenant)
    {
        var scope = scopes.CreateAsyncScope();
        DemoCaller.ActAsTenantAdmin(scope.ServiceProvider, tenant);
        return scope;
    }

    private static void Registered(Result<Domain.Truck> result, string? plate)
    {
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"Demo truck {plate}: {result.Error.Code}");
        }
    }
}
