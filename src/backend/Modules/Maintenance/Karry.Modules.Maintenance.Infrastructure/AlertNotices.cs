using System.Globalization;
using Karry.BuildingBlocks.Outbox;
using Karry.Modules.Maintenance.Domain;
using Karry.Modules.Notifications.Contracts;

namespace Karry.Modules.Maintenance.Infrastructure;

/// <summary>
/// US-P4-MNT-12 AC5: a new alert is told to the site's planners and storekeepers, and one still unordered past its date
/// to the site's managers. A notice carries the machine's code and the date, never a cost.
/// </summary>
internal sealed class AlertNotices(IEnumerable<INotices> notices)
    : IDomainEventSubscriber<ProcurementAlertRaised>, IDomainEventSubscriber<ProcurementAlertOverdue>
{
    /// <summary>The portal page a notice opens.</summary>
    private const string Page = "/maintenance/alerts";

    public Task HandleAsync(ProcurementAlertRaised domainEvent, DomainEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        var figures = domainEvent.Figures;
        var notice = new Notice(
            context.MessageId, NoticeTypes.PartToOrder, Words(domainEvent.AlertId, figures), Page, domainEvent.SiteId);
        return PublishAsync(context, notice, cancellationToken);
    }

    public Task HandleAsync(ProcurementAlertOverdue domainEvent, DomainEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        var figures = domainEvent.Figures;
        var notice = new Notice(
            context.MessageId, NoticeTypes.OrderOverdue, Words(domainEvent.AlertId, figures), Page, domainEvent.SiteId);
        return PublishAsync(context, notice, cancellationToken);
    }

    private static Dictionary<string, string> Words(Guid alertId, AlertFigures figures) => new(StringComparer.Ordinal)
    {
        ["alertId"] = alertId.ToString("D"),
        ["assetCode"] = figures.AssetCode,
        ["orderBy"] = figures.OrderBy.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    };

    private async Task PublishAsync(DomainEventContext context, Notice notice, CancellationToken cancellationToken)
    {
        var (connection, transaction) = DomainEventTransaction.Of(context);
        foreach (var inbox in notices)
        {
            await inbox.PublishAsync(connection, transaction, notice, cancellationToken).ConfigureAwait(false);
        }
    }
}
