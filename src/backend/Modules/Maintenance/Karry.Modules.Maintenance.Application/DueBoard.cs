using Karry.Modules.FieldOps.Contracts;
using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Application;

/// <summary>One task on one machine: where it stands (US-P4-MNT-07 AC2).</summary>
public sealed record DueItem
{
    public required PreventivePlan Plan { get; init; }

    public required PlanTask Task { get; init; }

    public required PlanMachine Machine { get; init; }

    public required Due Due { get; init; }

    /// <summary>The date the interval counts from; null when no baseline is kept yet.</summary>
    public DateOnly? Since { get; init; }

    /// <summary>The work order open for this round, if any.</summary>
    public Guid? OpenWorkOrder { get; init; }
}

/// <summary>
/// What is due, from the plans, the machines they are for, the rounds done and the verified use of each machine (decisions 2
/// to 8 of the P4.6 plan). Days are counted on UTC dates, as the remaining life is (C-28).
/// </summary>
public sealed class DueBoard(PlanMachines machines, PlanRounds rounds, IVerifiedUsage usage, IAlertStore settings)
{
    public async Task<IReadOnlyList<DueItem>> OfAsync(IReadOnlyList<PreventivePlan> plans, DateOnly today, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plans);
        var window = (await settings.SettingsAsync(cancellationToken).ConfigureAwait(false))?.Window ?? DueWindow.Default;
        var scoped = new List<(PreventivePlan Plan, IReadOnlyList<PlanMachine> Machines)>();
        foreach (var plan in plans.Where(p => !p.IsArchived))
        {
            scoped.Add((plan, await machines.OfAsync(plan, cancellationToken).ConfigureAwait(false)));
        }

        var anchors = await rounds.OfAsync([.. scoped.SelectMany(s => s.Plan.Tasks.Select(t => t.Id))], cancellationToken).ConfigureAwait(false);
        var replaced = ReplacedOn(scoped);
        var items = new List<DueItem>();
        foreach (var (plan, planMachines) in scoped)
        {
            foreach (var machine in planMachines)
            {
                foreach (var task in plan.Tasks.Where(t => !replaced.Contains((t.Id, machine.Machine.AssetId))))
                {
                    var anchor = anchors.GetValueOrDefault((task.Id, machine.Machine.AssetId), RoundAnchor.Unknown);
                    items.Add(await ItemAsync(new Round(plan, task, machine), anchor, (today, window), cancellationToken).ConfigureAwait(false));
                }
            }
        }

        return items;
    }

    private sealed record Round(PreventivePlan Plan, PlanTask Task, PlanMachine Machine);

    /// <summary>The tasks of a type's plan that a machine's own plan replaces on that machine.</summary>
    private static HashSet<(Guid TaskId, Guid AssetId)> ReplacedOn(List<(PreventivePlan Plan, IReadOnlyList<PlanMachine> Machines)> scoped) =>
        [.. scoped.Where(s => s.Plan.AssetId is not null)
            .SelectMany(s => s.Machines.SelectMany(m => s.Plan.Tasks.Where(t => t.Replaces is not null).Select(t => (t.Replaces!.Value, m.Machine.AssetId))))];

    private async Task<DueItem> ItemAsync(Round round, RoundAnchor anchor, (DateOnly Today, DueWindow Window) at, CancellationToken cancellationToken)
    {
        var interval = round.Task.Interval;
        var kind = interval.Unit is { } unit && round.Machine.MeterKinds.Contains(unit) ? unit : null;
        var since = anchor.Since ?? at.Today;
        var used = kind is null ? 0m : await UseSinceAsync(round.Machine.Machine.AssetId, kind, since, cancellationToken).ConfigureAwait(false);
        var due = Due.Of(new DueInput { Interval = interval, MeterKind = kind, Anchor = since, Today = at.Today, UseSince = used, Window = at.Window });
        return new DueItem { Plan = round.Plan, Task = round.Task, Machine = round.Machine, Due = due, Since = anchor.Since, OpenWorkOrder = anchor.OpenWorkOrder };
    }

    private async Task<decimal> UseSinceAsync(Guid assetId, string kind, DateOnly since, CancellationToken cancellationToken) =>
        (await usage.OfAssetAsync(assetId, kind, cancellationToken).ConfigureAwait(false)).Where(day => day.Day > since).Sum(day => day.Amount);
}
