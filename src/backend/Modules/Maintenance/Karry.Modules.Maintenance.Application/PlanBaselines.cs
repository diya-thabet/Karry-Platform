using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

public sealed record BaselineInput(Guid? TaskId, Guid? AssetId, DateOnly? Since);

/// <summary>The date each task counts from on each machine until a round is accepted (decision 6 of the P4.6 plan).</summary>
public sealed class PlanBaselines(IPlanStore store, PlanMachines machines, PlanDay day)
{
    public DateOnly Today => day.Today;

    public static readonly Error Invalid = Error.Validation(
        "maintenance.plan_baseline_invalid", "Name a task of the plan, a machine it applies to, and a day in the past, not older than ten years.");

    /// <summary>Gives every task of the plan a baseline (today) on each machine that has none yet. Never moves one.</summary>
    public async Task<bool> EnsureAsync(PreventivePlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var wanted = new List<PlanBaseline>();
        foreach (var machine in await machines.OfAsync(plan, cancellationToken).ConfigureAwait(false))
        {
            wanted.AddRange(plan.Tasks.Select(task => new PlanBaseline(day.Company, task.Id, machine.Machine.AssetId, day.Today)));
        }

        await store.SaveBaselinesAsync(wanted, overwrite: false, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>The planner says when the task was last done on the machine, before the platform knew.</summary>
    public async Task<Result<bool>> SetAsync(PreventivePlan plan, BaselineInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(input);
        var onMachine = (await machines.OfAsync(plan, cancellationToken).ConfigureAwait(false)).Any(m => m.Machine.AssetId == input.AssetId);
        var named = onMachine && plan.Tasks.Any(t => t.Id == input.TaskId);
        if (!named || !Recent(input.Since))
        {
            return Invalid;
        }

        await store.SaveBaselinesAsync([new PlanBaseline(day.Company, input.TaskId!.Value, input.AssetId!.Value, input.Since!.Value)], overwrite: true, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>A day that has come, not more than ten years ago.</summary>
    private bool Recent(DateOnly? given) => given is { } since && since <= day.Today && since >= day.Today.AddYears(-10);
}
