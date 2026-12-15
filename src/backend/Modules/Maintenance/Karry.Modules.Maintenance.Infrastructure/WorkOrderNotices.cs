using Karry.BuildingBlocks.Outbox;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.Modules.Notifications.Contracts;

namespace Karry.Modules.Maintenance.Infrastructure;

/// <summary>
/// US-P4-MNT-08: the site's mechanics hear that work was scheduled, and its planners and managers that finished work waits
/// for their verification. Who hears is the Notifications rule of the type, resolved when the notice is delivered.
/// </summary>
internal sealed class WorkOrderNotices(IEnumerable<INotices> notices, INoticeAudiences audiences) : IDomainEventSubscriber<WorkOrderChanged>
{
    /// <summary>The portal page a notice opens.</summary>
    private const string Page = "/maintenance/work-orders";

    /// <summary>The states that are told, and the notice of each.</summary>
    private static readonly Dictionary<string, string> Told = new(StringComparer.Ordinal)
    {
        ["scheduled"] = NoticeTypes.WorkScheduled,
        ["completed"] = NoticeTypes.WorkToVerify,
    };

    public async Task HandleAsync(WorkOrderChanged domainEvent, DomainEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        if (!Told.TryGetValue(domainEvent.Status, out var type))
        {
            return;
        }

        var (connection, transaction) = DomainEventTransaction.Of(context);
        var notice = new Notice(context.MessageId, type, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["workOrderId"] = domainEvent.WorkOrderId.ToString("D"),
            ["number"] = domainEvent.Number,
            ["assetCode"] = domainEvent.AssetCode,
        }, Page, domainEvent.SiteId);
        foreach (var each in await ForAsync(domainEvent, type, notice, cancellationToken).ConfigureAwait(false))
        {
            foreach (var inbox in notices)
            {
                await inbox.PublishAsync(connection, transaction, each, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// The notices to hand over: a scheduling notice is one for each person the work is planned for (C-23), told by their
    /// own name (each person gets it once, as the notice's source says);
    /// a verification notice goes to the roles of its rule. A planned person who is not a user of the company hears nothing.
    /// </summary>
    private async Task<IReadOnlyList<Notice>> ForAsync(WorkOrderChanged domainEvent, string type, Notice notice, CancellationToken cancellationToken)
    {
        if (type != NoticeTypes.WorkScheduled)
        {
            return [notice];
        }

        var told = new List<Notice>();
        foreach (var subject in domainEvent.Planned.Distinct(StringComparer.Ordinal))
        {
            if (await audiences.UserIdOfAsync(subject, cancellationToken).ConfigureAwait(false) is { } user)
            {
                told.Add(notice with { Person = user });
            }
        }

        return told;
    }
}
