using Karry.Modules.Inventory.Application;
using Quartz;

namespace Karry.Workers;

/// <summary>ADR-0057 §14: every night, each company's stock is compared with its ledger; a difference is logged as an error. One run at a time.</summary>
[DisallowConcurrentExecution]
internal sealed class StockLedgerCheckJob(StockLedgerCheck check) : IJob
{
    public const string Schedule = "0 20 2 * * ?";

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken) =>
        await check.RunAsync(cancellationToken).ConfigureAwait(false);
}
