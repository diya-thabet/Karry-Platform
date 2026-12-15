using Karry.BuildingBlocks.Outbox;
using Karry.Modules.Maintenance.Domain;
using Karry.Modules.Notifications.Contracts;

namespace Karry.Modules.Maintenance.Infrastructure;

/// <summary>
/// US-P4-MNT-07, US-P4-MNT-08 AC3: the site's planners hear that a plan made a work order, or that a breakdown was
/// reported from a tablet, so that they approve it. One notice per such work order; one a person asked for in the
/// portal is not told here. Who hears is the Notifications rule of the type.
/// </summary>
internal sealed class RequestNotices(IEnumerable<INotices> notices) : IDomainEventSubscriber<WorkOrderRequested>
{
    /// <summary>The notice of this request, or null for one a person asked for in the portal.</summary>
    private static string? TypeOf(WorkRequest request) =>
        request.PlanTaskId is not null ? NoticeTypes.ServiceDue : request.Photos.Count > 0 ? NoticeTypes.BreakdownReported : null;

    public async Task HandleAsync(WorkOrderRequested domainEvent, DomainEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        if (TypeOf(domainEvent.Request) is not { } type)
        {
            return;
        }

        var (connection, transaction) = DomainEventTransaction.Of(context);
        var notice = new Notice(context.MessageId, type, new Dictionary<string, string>(StringComparer.Ordinal)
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
