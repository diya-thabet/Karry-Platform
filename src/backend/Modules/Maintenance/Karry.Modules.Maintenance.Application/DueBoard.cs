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
        var due = new List<Round>();
        foreach (var (plan, planMachines) in scoped)
        {
            foreach (var machine in planMachines)
            {
                foreach (var task in plan.Tasks.Where(t => !replaced.Contains((t.Id, machine.Machine.AssetId))))
                {
                    var anchor = anchors.GetValueOrDefault((task.Id, machine.Machine.AssetId), RoundAnchor.Unknown);
                    due.Add(new Round(plan, task, machine, anchor));
                }
            }
        }

        var worked = await WorkedAsync(due, today, cancellationToken).ConfigureAwait(false);
        return [.. due.Select(round => ItemOf(round, worked, (today, window)))];
    }

    private sealed record Round(PreventivePlan Plan, PlanTask Task, PlanMachine Machine, RoundAnchor Anchor)
    {
        /// <summary>The meter the task counts on; null when it counts no use the machine measures.</summary>
        public MachineMeter? Meter => Task.Interval.Unit is { } unit && Machine.MeterKinds.Contains(unit) ? new MachineMeter(Machine.Machine.AssetId, unit) : null;
    }

    /// <summary>The verified days of every meter counted on, read once each, from the day after the earliest round that needs it.</summary>
    private async Task<IReadOnlyDictionary<MachineMeter, IReadOnlyList<DayUsage>>> WorkedAsync(List<Round> due, DateOnly today, CancellationToken cancellationToken)
    {
        var worked = new Dictionary<MachineMeter, IReadOnlyList<DayUsage>>();
        foreach (var meter in due.Where(r => r.Meter is not null).GroupBy(r => r.Meter!))
        {
            var from = meter.Min(r => r.Anchor.Since ?? today).AddDays(1);
            worked[meter.Key] = await usage.DaysAsync(meter.Key, new DayRange(from), cancellationToken).ConfigureAwait(false);
        }

        return worked;
    }

    /// <summary>The tasks of a type's plan that a machine's own plan replaces on that machine.</summary>
    private static HashSet<(Guid TaskId, Guid AssetId)> ReplacedOn(List<(PreventivePlan Plan, IReadOnlyList<PlanMachine> Machines)> scoped) =>
        [.. scoped.Where(s => s.Plan.AssetId is not null)
            .SelectMany(s => s.Machines.SelectMany(m => s.Plan.Tasks.Where(t => t.Replaces is not null).Select(t => (t.Replaces!.Value, m.Machine.AssetId))))];

    private static DueItem ItemOf(Round round, IReadOnlyDictionary<MachineMeter, IReadOnlyList<DayUsage>> worked, (DateOnly Today, DueWindow Window) at)
    {
        var since = round.Anchor.Since ?? at.Today;
        return new DueItem
        {
            Plan = round.Plan,
            Task = round.Task,
            Machine = round.Machine,
            Due = Due.Of(new DueInput
            {
                Interval = round.Task.Interval,
                MeterKind = round.Meter?.Kind,
                Anchor = since,
                Today = at.Today,
                UseSince = round.Meter is { } meter ? worked[meter].Where(day => day.Day > since).Sum(day => day.Amount) : 0m,
                Window = at.Window,
            }),
            Since = round.Anchor.Since,
            OpenWorkOrder = round.Anchor.OpenWorkOrder,
        };
    }
}
