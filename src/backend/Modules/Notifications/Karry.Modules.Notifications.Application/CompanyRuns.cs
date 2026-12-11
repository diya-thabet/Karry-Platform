using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Notifications.Application;

/// <summary>What a run over the companies did: how much it handled, and how many companies' runs failed.</summary>
public sealed record CompanyRun(int Done, int Failed);

/// <summary>A job's work done company by company, each in its own scope; one company's failure does not stop the others.</summary>
internal static class CompanyRuns
{
    public static async Task<CompanyRun> ForEachCompanyAsync(
        this IServiceScopeFactory scopes, Func<IServiceProvider, Task<int>> work, Action<Exception, TenantId> failed, CancellationToken cancellationToken)
    {
        IReadOnlyList<TenantId> companies;
        await using (var scope = scopes.CreateAsyncScope())
        {
            companies = await scope.ServiceProvider.GetRequiredService<ITenantDirectory>().ListAsync(cancellationToken).ConfigureAwait(false);
        }

        var (done, broken) = (0, 0);
        foreach (var company in companies)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(company);
                done += await work(scope.ServiceProvider).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                broken++;
                failed(ex, company);
            }
        }

        return new CompanyRun(done, broken);
    }
}
