using Karry.Modules.Notifications.Application;
using Quartz;

namespace Karry.Workers;

/// <summary>
/// SMS and WhatsApp messages (US-P3-NOT-01 AC3): every minute, the due ones are sent company by company, a failure
/// retried with backoff. One run at a time.
/// </summary>
[DisallowConcurrentExecution]
internal sealed class PhoneMessageJob(DeliverPhoneMessages deliver) : IJob
{
    public const string Schedule = "30 * * * * ?";

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken) =>
        await deliver.RunAsync(cancellationToken).ConfigureAwait(false);
}
