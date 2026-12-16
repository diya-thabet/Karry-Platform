namespace Karry.Modules.Maintenance.Domain;

/// <summary>What a work order's downtime event is made of.</summary>
internal sealed record DowntimeWork
{
    public required Guid WorkOrderId { get; init; }

    public required Guid AssetId { get; init; }

    public required Guid SiteId { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required string Cause { get; init; }
}

/// <summary>
/// The downtime a work order stands for (decision 3 of the P4.8 plan): one event per work order. It opens when the machine
/// stopped (a breakdown's time) or when work that needs the machine stopped starts, closes when the work is completed or
/// cancelled, and opens again on a rework.
/// </summary>
public static class WorkDowntime
{
    /// <summary>The event after the work order's last change: a new one, the one it already has (updated), or none.</summary>
    public static DowntimeEvent? Follow(WorkOrder order, DowntimeEvent? existing)
    {
        ArgumentNullException.ThrowIfNull(order);
        var downtime = existing ?? (StartOf(order) is { } start ? DowntimeEvent.OfWork(order.TenantId, Describe(order, start)) : null);
        downtime?.Follow(EndOf(order));
        return downtime;
    }

    private static DowntimeWork Describe(WorkOrder order, DateTimeOffset start) => new()
    {
        WorkOrderId = order.Id.Value,
        AssetId = order.AssetId,
        SiteId = order.SiteId,
        StartedAt = start,
        Cause = order.MachineStopped || order.Type == WorkOrderType.Corrective ? DowntimeCauses.Mechanical : DowntimeCauses.PlannedMaintenance,
    };

    /// <summary>A breakdown's machine stopped when it was seen (never later than it was told); other work stops it when it starts.</summary>
    private static DateTimeOffset? StartOf(WorkOrder order)
    {
        if (order.StoppedAt is { } seen)
        {
            return seen < order.RequestedAt ? seen : order.RequestedAt;
        }

        return order.DowntimeRequired ? order.StartedAt : null;
    }

    private static DateTimeOffset? EndOf(WorkOrder order) => order.Status switch
    {
        WorkOrderStatus.Completed or WorkOrderStatus.Verified or WorkOrderStatus.Closed => order.CompletedAt,
        WorkOrderStatus.Cancelled => order.CancelledAt,
        _ => null,
    };
}
