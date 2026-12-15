using Karry.Modules.Assets.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>Turns what was typed into a plan draft: finds the machine, keeps or gives the ids of tasks, checks what a task replaces.</summary>
public sealed class PlanScopes(IAssetDirectory machines, IPlanStore store, PlanAccess access)
{
    public static readonly Error ReplacesInvalid = Error.Validation(
        "maintenance.plan_replaces_invalid", "A machine's task can replace a task of its type's plan; nothing else can replace one.");

    /// <summary>The draft of a plan; <paramref name="current"/> is the plan being changed, null for a new one.</summary>
    public async Task<Result<PlanDraft>> DraftAsync(MaintenancePlanInput input, PreventivePlan? current, CancellationToken cancellationToken)
    {
        var scope = new PlanScope { AssetType = input.AssetType?.Trim(), AssetId = input.AssetId };
        if (!scope.IsValid())
        {
            return PreventivePlan.ScopeInvalid;
        }

        var site = await SiteAsync(scope, current, cancellationToken).ConfigureAwait(false);
        if (!site.IsSuccess)
        {
            return site.Error;
        }

        var tasks = TasksOf(input, current);
        var replaced = await ReplacementsAsync(scope, tasks, site.Value.Type, cancellationToken).ConfigureAwait(false);
        return replaced is null
            ? new PlanDraft { Name = input.Name ?? "", Scope = scope, SiteId = site.Value.Site, Tasks = tasks }
            : replaced;
    }

    /// <summary>Who may keep a plan for this scope, and the site and type of the machine of a machine's plan.</summary>
    private async Task<Result<(Guid? Site, string? Type)>> SiteAsync(PlanScope scope, PreventivePlan? current, CancellationToken cancellationToken)
    {
        if (scope.AssetId is not { } id)
        {
            return current is not null || access.KeepsTypes ? (null, scope.AssetType) : PlanOperations.Forbidden;
        }

        var machine = await machines.FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (machine is null || access.SiteOf(machine) is null)
        {
            return MachineRegistry.NotFound;
        }

        return access.KeepsFor(machine) ? (access.SiteOf(machine), machine.Type) : PlanOperations.Forbidden;
    }

    private static List<PlanTask> TasksOf(MaintenancePlanInput input, PreventivePlan? current)
    {
        var known = current?.Tasks.Select(t => t.Id).ToHashSet() ?? [];
        return [.. (input.Tasks ?? []).Select(t => new PlanTask
        {
            Id = t.Id is { } id && known.Contains(id) ? id : Guid.CreateVersion7(),
            Name = t.Name ?? "",
            Interval = new PlanInterval { Use = t.Interval?.Use, Unit = t.Interval?.Unit, Days = t.Interval?.Days },
            Checklist = [.. (t.Checklist ?? []).Select(line => line.Trim())],
            Kit = [.. (t.Kit ?? []).Select(line => line with { Name = line.Name.Trim() })],
            EstimatedMinutes = t.EstimatedMinutes,
            Replaces = t.Replaces,
        })];
    }

    /// <summary>An error when a task replaces something it may not: only a machine's task, only a task of its type's plans.</summary>
    private async Task<Error?> ReplacementsAsync(PlanScope scope, List<PlanTask> tasks, string? machineType, CancellationToken cancellationToken)
    {
        var replacing = tasks.Where(t => t.Replaces is not null).ToList();
        if (replacing.Count == 0)
        {
            return null;
        }

        if (scope.AssetId is null)
        {
            return ReplacesInvalid;
        }

        var offered = (await store.ListAsync(withArchived: false, cancellationToken).ConfigureAwait(false))
            .Where(p => p.AssetType == machineType).SelectMany(p => p.Tasks).Select(t => t.Id).ToHashSet();
        return replacing.All(t => offered.Contains(t.Replaces!.Value)) ? null : ReplacesInvalid;
    }
}
