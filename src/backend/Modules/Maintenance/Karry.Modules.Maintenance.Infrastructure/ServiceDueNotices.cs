using Karry.BuildingBlocks.Outbox;
using Karry.Modules.Maintenance.Domain;
using Karry.Modules.Notifications.Contracts;

namespace Karry.Modules.Maintenance.Infrastructure;

/// <summary>
/// US-P4-MNT-07: the site's planners hear that a plan made a work order, so that they approve it. One notice per work
/// order a plan made; a work order asked for by a person is not told here. Who hears is the Notifications rule of the type.
/// </summary>
internal sealed class ServiceDueNotices(IEnumerable<INotices> notices) : IDomainEventSubscriber<WorkOrderRequested>
{
    public async Task HandleAsync(WorkOrderRequested domainEvent, DomainEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        if (domainEvent.Request.PlanTaskId is null)
        {
            return;
        }

        var (connection, transaction) = DomainEventTransaction.Of(context);
        var notice = new Notice(context.MessageId, NoticeTypes.ServiceDue, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["workOrderId"] = domainEvent.WorkOrderId.ToString("D"),
            ["number"] = domainEvent.Number,
            ["assetCode"] = domainEvent.Request.AssetCode,
        }, "/maintenance/work-orders", domainEvent.SiteId);
        foreach (var inbox in notices)
        {
            await inbox.PublishAsync(connection, transaction, notice, cancellationToken).ConfigureAwait(false);
        }
    }
}
