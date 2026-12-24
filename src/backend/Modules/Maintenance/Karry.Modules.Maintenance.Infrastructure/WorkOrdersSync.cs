using Karry.BuildingBlocks.Sync;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Maintenance.Infrastructure;

/// <summary>A checklist line as the field app keeps it.</summary>
public sealed record WorkTaskSyncRow(string Title, bool Done);

/// <summary>
/// A work order as the field app keeps it (<c>@karry/offline</c> <c>WorkOrderRow</c>): what to do and where, when, and for
/// whom. <see cref="PlannedFor"/> are the user IDs the work is planned for (the tablet shows a person their own first).
/// Never a cost or a rate (sensitive).
/// </summary>
public sealed record WorkOrderSyncRow(
    Guid Id, string Number, Guid AssetId, string AssetCode, string Type, string Priority, string Status, string Description, bool MachineStopped)
{
    public IReadOnlyList<WorkTaskSyncRow> Tasks { get; init; } = [];

    public DateTimeOffset? PlannedStart { get; init; }

    public DateTimeOffset? PlannedEnd { get; init; }

    public IReadOnlyList<Guid> PlannedFor { get; init; } = [];
}

/// <summary>
/// The <c>work_orders</c> collection of the tablet's pull (US-P4-MNT-09 AC1): the work orders of the tablet's site that
/// are scheduled or in progress, so a mechanic sees them with no network. One that is completed, cancelled or on another
/// site is sent as a remove. A store tablet gets those that take parts instead (ADR-0059 §9); a desk gets none.
/// </summary>
internal sealed class WorkOrdersSync(MaintenanceDbContext db, INoticeAudiences audiences) : ISyncSource
{
    public const string Collection = "workOrders";

    /// <summary>What a mechanic works on, and what a store may still hand parts to.</summary>
    private static readonly Dictionary<string, WorkOrderStatus[]> ByRole = new(StringComparer.Ordinal)
    {
        [DeviceRoles.Field] = [WorkOrderStatus.Scheduled, WorkOrderStatus.InProgress],
        [DeviceRoles.Store] = WorkOrderDirectory.Open,
    };

    public async Task<IReadOnlyList<SyncDelta>> ChangesAsync(SyncScope scope, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (!ByRole.TryGetValue(scope.Role, out var wanted))
        {
            return [];
        }

        var orders = await db.WorkOrders.AsNoTracking()
            .Where(o => since == null ? o.SiteId == scope.SiteId && wanted.Contains(o.Status) : o.ChangedAt >= since)
            .OrderBy(o => o.Year).ThenBy(o => o.Sequence)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var (keep, drop) = (orders.Where(o => o.SiteId == scope.SiteId && wanted.Contains(o.Status)).ToList(), orders.Where(o => o.SiteId != scope.SiteId || !wanted.Contains(o.Status)).ToList());
        var rows = new List<object>();
        foreach (var order in keep)
        {
            rows.Add(await RowAsync(order, cancellationToken).ConfigureAwait(false));
        }

        return [new SyncDelta(Collection, rows, [.. drop.Select(o => o.Id.Value)])];
    }

    private async Task<WorkOrderSyncRow> RowAsync(WorkOrder order, CancellationToken cancellationToken)
    {
        var people = new List<Guid>();
        foreach (var subject in order.Plan?.Mechanics ?? [])
        {
            if (await audiences.UserIdOfAsync(subject, cancellationToken).ConfigureAwait(false) is { } user)
            {
                people.Add(user);
            }
        }

        return new WorkOrderSyncRow(
            order.Id.Value, order.Number, order.AssetId, order.AssetCode, Name(order.Type), Name(order.Priority), Name(order.Status), order.Description, order.MachineStopped)
        {
            Tasks = [.. order.Tasks.Select(t => new WorkTaskSyncRow(t.Title, t.Done))],
            PlannedStart = order.Plan?.Start,
            PlannedEnd = order.Plan?.End,
            PlannedFor = people,
        };
    }

    private static string Name<T>(T value)
        where T : struct, Enum => value.ToString().ToLowerInvariant();
}
