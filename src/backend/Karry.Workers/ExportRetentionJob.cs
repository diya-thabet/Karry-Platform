using Karry.Modules.Tenancy.Application;
using Quartz;

namespace Karry.Workers;

/// <summary>Hourly deletion of export files past their seven days (ADR-0050). Idempotent; one run at a time.</summary>
[DisallowConcurrentExecution]
internal sealed class ExportRetentionJob(DeleteExpiredExports delete) : IJob
{
    public const string Schedule = "0 20 * * * ?";

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken) =>
        await delete.RunAsync(cancellationToken).ConfigureAwait(false);
}
