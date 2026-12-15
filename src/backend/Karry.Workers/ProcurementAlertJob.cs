using Karry.Modules.Maintenance.Application;
using Quartz;

namespace Karry.Workers;

/// <summary>
/// US-P4-MNT-12: every night, the parts that now have too little life left get their procurement alert, company by
/// company. One run at a time.
/// </summary>
[DisallowConcurrentExecution]
internal sealed class ProcurementAlertJob(RaiseProcurementAlerts raise) : IJob
{
    public const string Schedule = "0 40 1 * * ?";

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken) =>
        await raise.RunAsync(cancellationToken).ConfigureAwait(false);
}
