using System.Globalization;
using Karry.BuildingBlocks.Outbox;
using Karry.Modules.Documents.Domain;
using Karry.Modules.Notifications.Contracts;

namespace Karry.Modules.Documents.Infrastructure;

/// <summary>Tells the people who receive the monthly report that it is there (US-P3-INT-02 AC3): its month, never a figure.</summary>
internal sealed class ReportNotices(IEnumerable<INotices> notices) : IDomainEventSubscriber<MonthlyReportIssued>
{
    public async Task HandleAsync(MonthlyReportIssued domainEvent, DomainEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        var (connection, transaction) = DomainEventTransaction.Of(context);
        var notice = new Notice(context.MessageId, NoticeTypes.MonthlyReport, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["month"] = domainEvent.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        }, "/reports", null);
        foreach (var inbox in notices)
        {
            await inbox.PublishAsync(connection, transaction, notice, cancellationToken).ConfigureAwait(false);
        }
    }
}
