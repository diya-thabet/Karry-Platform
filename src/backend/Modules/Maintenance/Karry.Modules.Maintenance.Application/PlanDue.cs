using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>What is due on the machines of the caller's sites, the most urgent first (US-P4-MNT-07 AC2).</summary>
public sealed class PlanDue(IPlanStore store, DueBoard board, PlanAccess access, PlanBaselines baselines)
{
    public async Task<IReadOnlyList<DueItem>> ListAsync(CancellationToken cancellationToken)
    {
        var plans = await store.ListAsync(withArchived: false, cancellationToken).ConfigureAwait(false);
        var items = await board.OfAsync(plans, baselines.Today, cancellationToken).ConfigureAwait(false);
        return [.. items.Where(i => access.Sees(i.Machine.Machine)).OrderByDescending(i => i.Due.State).ThenBy(i => i.Due.DaysLeft ?? int.MaxValue).ThenBy(i => i.Machine.Machine.Code, StringComparer.Ordinal)];
    }

    /// <summary>The planner's word on when a task was last done on a machine.</summary>
    public async Task<Result<bool>> SetBaselineAsync(PlanId id, BaselineInput input, CancellationToken cancellationToken)
    {
        var plan = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (plan is null || !access.Sees(plan))
        {
            return PlanOperations.NotFound;
        }

        return access.Keeps(plan) ? await baselines.SetAsync(plan, input, cancellationToken).ConfigureAwait(false) : PlanOperations.Forbidden;
    }
}
