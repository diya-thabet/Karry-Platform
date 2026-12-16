using System.Globalization;
using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Application;

/// <summary>Makes a work order without a signed-in person: numbered by the company, once per task and machine while one is open.</summary>
public sealed class WorkMaker(IWorkOrderStore orders, PlanDay day)
{
    private const int Attempts = 5;

    /// <summary>The name the ledger gives work nobody asked for.</summary>
    public const string Actor = "karry";

    /// <summary>The work order made, or null when it could not be: another is open for the task, or the number kept being taken.</summary>
    public async Task<WorkOrder?> MakeAsync(WorkRequest request, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var sequence = await orders.NextSequenceAsync(day.Now.Year, cancellationToken).ConfigureAwait(false);
            var made = WorkOrder.Request(new Doer(clock, Actor), new NewWorkOrder { Tenant = day.Company, Year = day.Now.Year, Sequence = sequence, Request = request });
            if (!made.IsSuccess)
            {
                return null;
            }

            if (await orders.TrySaveAsync(made.Value, cancellationToken).ConfigureAwait(false))
            {
                return made.Value;
            }
        }

        return null;
    }
}

/// <summary>
/// US-P4-MNT-07 AC3: a work order for each task that is due soon or overdue and has none open. New machines get their
/// baseline first. Requested, not approved: a planner approves, so nothing is scheduled unattended.
/// </summary>
public sealed class PreventiveWork(IPlanStore plans, DueBoard board, WorkMaker maker, PlanBaselines baselines)
{
    private const int DescriptionMax = 1000;

    /// <summary>How many work orders were made.</summary>
    public async Task<int> RunAsync(TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var all = await plans.ListAsync(withArchived: false, cancellationToken).ConfigureAwait(false);
        foreach (var plan in all)
        {
            await baselines.EnsureAsync(plan, cancellationToken).ConfigureAwait(false);
        }

        var made = 0;
        var now = clock.GetUtcNow();
        foreach (var item in await board.OfAsync(all, baselines.Today, cancellationToken).ConfigureAwait(false))
        {
            if (Wanted(item) && RequestOf(item, now) is { } request)
            {
                made += await maker.MakeAsync(request, clock, cancellationToken).ConfigureAwait(false) is null ? 0 : 1;
            }
        }

        return made;
    }

    /// <summary>Whether the task is due soon or overdue and has no work order open.</summary>
    private static bool Wanted(DueItem item) => item.Due.State is DueState.DueSoon or DueState.Overdue && item.OpenWorkOrder is null;

    /// <summary>The work asked for: the task's checklist, and its kit and duration in the description. Null on a machine with no site.</summary>
    private static WorkRequest? RequestOf(DueItem item, DateTimeOffset now)
    {
        if (item.Machine.Machine.SiteAt(now) is not { } site)
        {
            return null;
        }

        return new WorkRequest
        {
            AssetId = item.Machine.Machine.AssetId,
            AssetCode = item.Machine.Machine.Code,
            SiteId = site,
            Type = WorkOrderType.Preventive,
            Priority = WorkOrderPriority.Normal,
            Description = DescriptionOf(item),
            DowntimeRequired = false,
            Tasks = item.Task.Checklist,
            PlanTaskId = item.Task.Id,
        };
    }

    /// <summary>The plan, the task, its kit and its duration, as a work order says them.</summary>
    internal static string DescriptionOf(DueItem item)
    {
        var task = item.Task;
        var kit = task.Kit.Count == 0 ? "" : $" · {string.Join(", ", task.Kit.Select(k => string.Create(CultureInfo.InvariantCulture, $"{k.Name} x{k.Quantity:0.##}")))}";
        var minutes = task.EstimatedMinutes is { } m ? $" · {m} min" : "";
        var description = $"{item.Plan.Name}: {task.Name}{kit}{minutes}";
        return description.Length > DescriptionMax ? description[..DescriptionMax] : description;
    }
}
