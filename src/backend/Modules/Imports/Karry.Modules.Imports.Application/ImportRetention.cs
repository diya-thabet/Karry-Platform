using Karry.BuildingBlocks.Storage;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Karry.Modules.Imports.Application;

/// <summary>
/// Deletes the original files of imports older than 90 days (ADR-0027 §9), tenant by tenant, and records each deletion
/// in the company's ledger. The bucket's lifecycle rule is the second line in production.
/// </summary>
public sealed partial class DeleteExpiredImportFiles(IServiceScopeFactory scopes, TimeProvider clock, ILogger<DeleteExpiredImportFiles> logger)
{
    private const int Batch = 200;

    public async Task<ImportRetentionRun> RunAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<TenantId> tenants;
        await using (var scope = scopes.CreateAsyncScope())
        {
            tenants = await scope.ServiceProvider.GetRequiredService<ITenantDirectory>().ListAsync(cancellationToken).ConfigureAwait(false);
        }

        var before = clock.GetUtcNow() - ImportFiles.Retention;
        var deleted = 0;
        var failed = 0;
        foreach (var tenant in tenants)
        {
            try
            {
                deleted += await DeleteForAsync(tenant, before, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                LogTenantFailed(logger, ex, tenant.ToString());
            }
        }

        LogRun(logger, tenants.Count, deleted, failed);
        return new ImportRetentionRun(tenants.Count, deleted, failed);
    }

    private async Task<int> DeleteForAsync(TenantId tenant, DateTimeOffset before, CancellationToken cancellationToken)
    {
        var deleted = 0;
        while (true)
        {
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            services.GetRequiredService<ITenantContext>().Set(tenant);
            var store = services.GetRequiredService<IImportJobStore>();
            var files = services.GetRequiredService<IObjectStore>();
            var jobs = await store.FilesUploadedBeforeAsync(before, Batch, cancellationToken).ConfigureAwait(false);
            foreach (var job in jobs)
            {
                // Deleting an object that is already gone succeeds, so a run stopped half-way is simply repeated.
                await files.DeleteAsync(ImportFiles.Key(job), cancellationToken).ConfigureAwait(false);
                job.FileDeleted(clock);
            }

            await store.SaveAsync(cancellationToken).ConfigureAwait(false);
            deleted += jobs.Count;
            if (jobs.Count < Batch)
            {
                return deleted;
            }
        }
    }

    [LoggerMessage(EventId = 7102, Level = LogLevel.Error, Message = "Expired import files of tenant {Tenant} could not be deleted")]
    private static partial void LogTenantFailed(ILogger logger, Exception exception, string tenant);

    [LoggerMessage(EventId = 7103, Level = LogLevel.Information, Message = "Import retention: {Tenants} tenants, {Deleted} file(s) deleted, {Failed} failed")]
    private static partial void LogRun(ILogger logger, int tenants, int deleted, int failed);
}

public sealed record ImportRetentionRun(int Tenants, int Deleted, int Failed);
