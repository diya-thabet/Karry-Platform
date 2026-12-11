using Karry.Modules.Documents.Application;
using Quartz;

namespace Karry.Workers;

/// <summary>
/// The monthly savings and integrity report (US-P3-INT-02 AC3, ADR-0053): hourly, each company whose local time is
/// between 07:00 and noon and has no report of last month yet gets it. One run at a time.
/// </summary>
[DisallowConcurrentExecution]
internal sealed class MonthlyReportJob(IssueDueReports reports) : IJob
{
    public const string Schedule = "0 5 * * * ?";

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken) =>
        await reports.RunAsync(cancellationToken).ConfigureAwait(false);
}
