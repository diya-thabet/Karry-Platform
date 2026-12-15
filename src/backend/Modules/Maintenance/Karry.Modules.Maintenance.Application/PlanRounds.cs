using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Application;

/// <summary>Where a task stands on a machine as the records say: the date it counts from, and the work order open for it.</summary>
public sealed record RoundAnchor(DateOnly? Since, Guid? OpenWorkOrder)
{
    public static readonly RoundAnchor Unknown = new(null, null);
}

/// <summary>
/// The date the interval of a task counts from on a machine (decision 4 of the P4.6 plan): the latest of its baseline, the
/// completion of its latest accepted (verified or closed) work order, and the cancellation of one a plan made (a skip).
/// </summary>
public sealed class PlanRounds(IPlanStore plans, IWorkOrderStore orders)
{
    public async Task<IReadOnlyDictionary<(Guid TaskId, Guid AssetId), RoundAnchor>> OfAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(taskIds);
        var anchors = new Dictionary<(Guid, Guid), RoundAnchor>();
        foreach (var baseline in await plans.BaselinesAsync(taskIds, cancellationToken).ConfigureAwait(false))
        {
            anchors[(baseline.PlanTaskId, baseline.AssetId)] = new RoundAnchor(baseline.Since, null);
        }

        foreach (var order in await orders.OfPlanTasksAsync(taskIds, cancellationToken).ConfigureAwait(false))
        {
            var key = (order.PlanTaskId!.Value, order.AssetId);
            anchors[key] = Merge(anchors.GetValueOrDefault(key, RoundAnchor.Unknown), order);
        }

        return anchors;
    }

    private static RoundAnchor Merge(RoundAnchor current, WorkOrder order) => order.Status switch
    {
        WorkOrderStatus.Verified or WorkOrderStatus.Closed => current with { Since = Latest(current.Since, order.CompletedAt) },
        WorkOrderStatus.Cancelled => current with { Since = Latest(current.Since, order.CancelledAt) },
        _ => current with { OpenWorkOrder = order.Id.Value },
    };

    private static DateOnly? Latest(DateOnly? current, DateTimeOffset? at)
    {
        var day = at is { } instant ? DateOnly.FromDateTime(instant.UtcDateTime) : (DateOnly?)null;
        return day is null ? current : current is null || day > current ? day : current;
    }
}
