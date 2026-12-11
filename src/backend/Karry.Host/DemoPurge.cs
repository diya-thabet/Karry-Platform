using Karry.BuildingBlocks.Storage;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Application;
using Karry.Modules.Tenancy.Application;
using Karry.Modules.Tenancy.Infrastructure;
using Karry.SharedKernel.Tenancy;

namespace Karry.Host;

/// <summary>
/// <c>Karry.Host purge-demos</c> (US-P3-GRW-01 AC2, ADR-0054): erases every demo company past its date: closes its
/// sign-in accounts, removes its export files, then its data. Run it daily as an operations task; it is a command
/// because it needs the schema owner's connection, which the running services never hold. Its output is the record of
/// the erasure, since the company's own ledger goes with it.
/// </summary>
internal static class DemoPurge
{
    public static async Task RunAsync(IServiceProvider services, string ownerConnectionString, CancellationToken cancellationToken)
    {
        var purge = new DemoTenantPurge(ownerConnectionString, services.GetRequiredService<TimeProvider>());
        var expired = await purge.ExpiredAsync(cancellationToken).ConfigureAwait(false);
        foreach (var tenant in expired)
        {
            await CloseOutsideTheDatabaseAsync(services, new TenantId(tenant), cancellationToken).ConfigureAwait(false);
            if (await purge.PurgeAsync(tenant, cancellationToken).ConfigureAwait(false))
            {
                Console.WriteLine($"demo company {tenant}: erased");
            }
        }

        Console.WriteLine($"{expired.Count} expired demo company(ies)");
    }

    /// <summary>First what the database rows point to, so that a failure here leaves the rows to try again from.</summary>
    private static async Task CloseOutsideTheDatabaseAsync(IServiceProvider services, TenantId tenant, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(tenant);
        var accounts = scope.ServiceProvider.GetRequiredService<IIdentityProvider>();
        foreach (var subject in await scope.ServiceProvider.GetRequiredService<IIdentityStore>().SubjectsAsync(cancellationToken).ConfigureAwait(false))
        {
            await accounts.DisableAndSignOutAsync(subject, cancellationToken).ConfigureAwait(false);
        }

        var files = scope.ServiceProvider.GetRequiredService<IObjectStore>();
        foreach (var export in await scope.ServiceProvider.GetRequiredService<ITenantExportStore>().RecentAsync(int.MaxValue, cancellationToken).ConfigureAwait(false))
        {
            if (export is { FileDeletedAt: null, ReadyAt: not null })
            {
                await files.DeleteAsync(ExportFiles.Key(export), cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
