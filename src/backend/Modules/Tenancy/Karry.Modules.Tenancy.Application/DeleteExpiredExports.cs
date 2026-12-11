using Karry.BuildingBlocks.Storage;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Karry.Modules.Tenancy.Application;

public sealed record ExportRetentionRun(int Tenants, int Deleted, int Failed);

/// <summary>
/// Deletes the files of exports past their seven days (ADR-0050), company by company, each deletion in its ledger.
/// A run stopped half-way is simply repeated.
/// </summary>
public sealed partial class DeleteExpiredExports(IServiceScopeFactory scopes, TimeProvider clock, ILogger<DeleteExpiredExports> logger)
{
    private const int Batch = 100;

    public async Task<ExportRetentionRun> RunAtAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        IReadOnlyList<TenantId> tenants;
        await using (var scope = scopes.CreateAsyncScope())
        {
            tenants = await scope.ServiceProvider.GetRequiredService<ITenantDirectory>().ListAsync(cancellationToken).ConfigureAwait(false);
        }

        var (deleted, failed) = (0, 0);
        foreach (var tenant in tenants)
        {
            try
            {
                deleted += await DeleteForAsync(tenant, now, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                LogTenantFailed(logger, ex, tenant.ToString());
            }
        }

        return new ExportRetentionRun(tenants.Count, deleted, failed);
    }

    public Task<ExportRetentionRun> RunAsync(CancellationToken cancellationToken) => RunAtAsync(clock.GetUtcNow(), cancellationToken);

    private async Task<int> DeleteForAsync(TenantId tenant, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(tenant);
        var store = scope.ServiceProvider.GetRequiredService<ITenantExportStore>();
        var expired = await store.ExpiredAsync(now, Batch, cancellationToken).ConfigureAwait(false);
        if (expired.Count == 0)
        {
            return 0;
        }

        var files = scope.ServiceProvider.GetRequiredService<IObjectStore>();
        foreach (var export in expired)
        {
            await files.DeleteAsync(ExportFiles.Key(export), cancellationToken).ConfigureAwait(false);
            export.FileDeleted(clock);
        }

        await store.SaveAsync(cancellationToken).ConfigureAwait(false);
        return expired.Count;
    }

    [LoggerMessage(EventId = 7201, Level = LogLevel.Error, Message = "Expired exports of tenant {Tenant} could not be deleted")]
    private static partial void LogTenantFailed(ILogger logger, Exception exception, string tenant);
}
