using Karry.Modules.Assets.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>A task or part chosen for the stop.</summary>
public sealed record ChosenItem(string? Kind, Guid? Id);

/// <summary>The planner's version of a proposal: the machine, when it stops and who works, and what is done.</summary>
public sealed record AcceptStopInput
{
    public Guid? AssetId { get; init; }

    public WorkPlanInput? Plan { get; init; }

    public IReadOnlyList<ChosenItem>? Items { get; init; }
}

/// <summary>
/// US-P4-MNT-14 AC3: one work order per item, the one already asked for it when there is one, approved and scheduled for
/// the stop. Everything is checked against what is due now before any work order is made.
/// </summary>
public sealed class StopAcceptance(StopProposals proposals, WorkOrderOperations orders, StopCheck check)
{
    public async Task<Result<IReadOnlyList<WorkOrder>>> AcceptAsync(AcceptStopInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var allowed = await check.MachineAsync(input, cancellationToken).ConfigureAwait(false);
        if (!allowed.IsSuccess)
        {
            return allowed.Error;
        }

        var candidates = await proposals.CandidatesAsync(new FittedMachine(allowed.Value.Machine, allowed.Value.SiteId), cancellationToken).ConfigureAwait(false);
        var chosen = check.Items(input, candidates);
        if (!chosen.IsSuccess)
        {
            return chosen.Error;
        }

        var made = new List<WorkOrder>();
        foreach (var item in chosen.Value)
        {
            var scheduled = await ScheduleAsync((allowed.Value, item), input.Plan!, cancellationToken).ConfigureAwait(false);
            if (!scheduled.IsSuccess)
            {
                return scheduled.Error;
            }

            made.Add(scheduled.Value);
        }

        return made;
    }

    private async Task<Result<WorkOrder>> ScheduleAsync((StopMachine Machine, StopCandidate Item) work, WorkPlanInput plan, CancellationToken cancellationToken)
    {
        var found = work.Item.WorkOrder is { } asked
            ? await orders.StopMachineAsync(new WorkOrderId(asked), cancellationToken).ConfigureAwait(false)
            : await orders.RaiseAsync(RequestOf(work.Machine, work.Item), cancellationToken).ConfigureAwait(false);
        if (found.IsSuccess && found.Value.Status == WorkOrderStatus.Requested)
        {
            found = await orders.ActAsync(found.Value.Id, new WorkStepInput("approve", null, null), cancellationToken).ConfigureAwait(false);
        }

        return found.IsSuccess
            ? await orders.ActAsync(found.Value.Id, new WorkStepInput("schedule", null, plan), cancellationToken).ConfigureAwait(false)
            : found;
    }

    private static WorkRequest RequestOf(StopMachine at, StopCandidate item)
    {
        var part = item.Kind == StopCandidate.Part;
        return new WorkRequest
        {
            AssetId = at.Machine.AssetId,
            AssetCode = at.Machine.Code,
            SiteId = at.SiteId,
            Type = part ? WorkOrderType.Replacement : WorkOrderType.Preventive,
            Priority = WorkOrderPriority.Normal,
            Description = item.Description,
            DowntimeRequired = true,
            Tasks = item.Checklist,
            PlanTaskId = part ? null : item.Id,
            Replacement = part ? new PartToReplace(item.Id, item.ComponentTypeId) : null,
        };
    }
}

/// <summary>A machine the caller plans work on, and its site.</summary>
public sealed record StopMachine(AssetSummary Machine, Guid SiteId);

/// <summary>What has to hold before a stop is accepted.</summary>
public sealed class StopCheck(IAssetDirectory assets, MachineRegistry registry, WorkOrderAccess access, WorkMechanics mechanics, PlanDay day)
{
    public static readonly Error Invalid = Error.Validation(
        "maintenance.grouping_accept_invalid", "Name the machine, a start before an end, the mechanics and at least one item.");

    public static readonly Error TooLate = Error.Validation(
        "maintenance.grouping_stop_too_late", "The stop is after the day one of its items is due, or in the past.");

    public static readonly Error Stale = Error.Conflict(
        "maintenance.grouping_proposal_stale", "Something on this stop is no longer due or is already planned: load the proposals again.");

    public async Task<Result<StopMachine>> MachineAsync(AcceptStopInput input, CancellationToken cancellationToken)
    {
        if (!Complete(input))
        {
            return Invalid;
        }

        var machine = await assets.FindAsync(input.AssetId!.Value, cancellationToken).ConfigureAwait(false);
        if (SeenSite(machine) is not { } site)
        {
            return MachineRegistry.NotFound;
        }

        return await mechanics.RefusalAsync(input.Plan!.Mechanics!, site, cancellationToken).ConfigureAwait(false) is { } refused
            ? refused
            : new StopMachine(machine!, site);
    }

    private static bool Complete(AcceptStopInput input) =>
        input.AssetId is not null && input.Items is { Count: > 0 } && input.Plan is { } plan && Planned(plan);

    private static bool Planned(WorkPlanInput plan) => plan.End > plan.Start && plan.Mechanics?.Count is > 0 and <= WorkOrder.MaxMechanics;

    /// <summary>Who a stop on this site may be planned for; nobody when the caller does not plan there.</summary>
    public async Task<IReadOnlyList<WorkPerson>> MechanicsAsync(Guid siteId, CancellationToken cancellationToken) =>
        access.MayPlanOn(siteId) ? await mechanics.CandidatesAsync(siteId, cancellationToken).ConfigureAwait(false) : [];

    /// <summary>The site of a machine in service where the caller plans work.</summary>
    private Guid? SeenSite(AssetSummary? machine) =>
        machine is { Disposed: false } && registry.SiteOf(machine) is { } site && access.MayPlanOn(site) ? site : null;

    /// <summary>The chosen items among those due now, each due on or after the stop's day.</summary>
    public Result<IReadOnlyList<StopCandidate>> Items(AcceptStopInput input, IReadOnlyList<StopCandidate> due)
    {
        var chosen = input.Items!.Distinct().Select(i => due.FirstOrDefault(c => c.Id == i.Id && c.Kind == i.Kind)).ToList();
        if (chosen.Any(c => c?.DueInDays is null))
        {
            return Stale;
        }

        var inDays = DaysFromToday(input.Plan!.Start!.Value);
        return inDays >= 0 && chosen.All(c => inDays <= Math.Max(0, c!.DueInDays!.Value)) ? chosen.ConvertAll(c => c!) : TooLate;
    }

    private int DaysFromToday(DateTimeOffset at) => DateOnly.FromDateTime(at.UtcDateTime).DayNumber - day.Today.DayNumber;
}
