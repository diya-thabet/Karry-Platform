using Karry.Modules.Maintenance.Application;
using Quartz;

namespace Karry.Workers;

/// <summary>
/// US-P4-MNT-07 AC3: every night, each preventive task that is due soon or overdue and has no work order open gets one,
/// company by company. One run at a time.
/// </summary>
[DisallowConcurrentExecution]
internal sealed class PreventiveWorkJob(RaisePreventiveWork raise) : IJob
{
    public const string Schedule = "0 10 2 * * ?";

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken) =>
        await raise.RunAsync(cancellationToken).ConfigureAwait(false);
}
