using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>The preventive plans of the company (US-P4-MNT-07). Read and written in the caller's unit of work (RLS).</summary>
public interface IPlanStore
{
    Task<PreventivePlan?> FindAsync(PlanId id, CancellationToken cancellationToken);

    /// <summary>The plans, newest first; archived ones only when asked for.</summary>
    Task<IReadOnlyList<PreventivePlan>> ListAsync(bool withArchived, CancellationToken cancellationToken);

    Task<bool> TrySaveAsync(PreventivePlan plan, CancellationToken cancellationToken);

    Task<IReadOnlyList<PlanBaseline>> BaselinesAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken);

    /// <summary>Adds the baselines the company does not have yet; with <paramref name="overwrite"/>, moves the ones it has.</summary>
    Task SaveBaselinesAsync(IReadOnlyList<PlanBaseline> wanted, bool overwrite, CancellationToken cancellationToken);
}

public sealed record MaintenancePlanIntervalInput(decimal? Use, string? Unit, int? Days);

public sealed record MaintenancePlanTaskInput
{
    /// <summary>Set for a task the plan already has; a task without one, or with one the plan does not know, is new.</summary>
    public Guid? Id { get; init; }

    public string? Name { get; init; }

    public MaintenancePlanIntervalInput? Interval { get; init; }

    public IReadOnlyList<string>? Checklist { get; init; }

    public IReadOnlyList<KitLine>? Kit { get; init; }

    public int? EstimatedMinutes { get; init; }

    public Guid? Replaces { get; init; }
}

/// <summary>A plan as it is typed: what it is for is set once, when it is made.</summary>
public sealed record MaintenancePlanInput
{
    public string? Name { get; init; }

    public string? AssetType { get; init; }

    public Guid? AssetId { get; init; }

    public IReadOnlyList<MaintenancePlanTaskInput>? Tasks { get; init; }
}

/// <summary>The plan a change is for, and the version the person was looking at; null when they do not say (H-C1).</summary>
public readonly record struct HeldPlan(PlanId Id, uint? Version = null);

/// <summary>Keeping the plans: who sees them, who makes and changes them.</summary>
public sealed class PlanOperations(IPlanStore store, PlanAccess access, PlanScopes scopes, PlanBaselines baselines)
{
    public static readonly Error NotFound = Error.NotFound("maintenance.plan_not_found", "No such plan.");

    public static readonly Error Forbidden = Error.Forbidden("maintenance.plan_forbidden", "You do not keep the plans of this machine or type.");

    public async Task<IReadOnlyList<PreventivePlan>> ListAsync(bool withArchived, CancellationToken cancellationToken) =>
        [.. (await store.ListAsync(withArchived, cancellationToken).ConfigureAwait(false)).Where(access.Sees)];

    public async Task<Result<PreventivePlan>> GetAsync(PlanId id, CancellationToken cancellationToken)
    {
        var plan = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        return plan is not null && access.Sees(plan) ? plan : NotFound;
    }

    public async Task<Result<PreventivePlan>> CreateAsync(MaintenancePlanInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var draft = await scopes.DraftAsync(input, null, cancellationToken).ConfigureAwait(false);
        if (!draft.IsSuccess)
        {
            return draft.Error;
        }

        var made = PreventivePlan.Create(access.Me, access.Company, draft.Value);
        return made.IsSuccess ? await SavedAsync(made.Value, cancellationToken).ConfigureAwait(false) : made.Error;
    }

    public async Task<Result<PreventivePlan>> ReviseAsync(HeldPlan held, MaintenancePlanInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var plan = await KeptAsync(held.Id, cancellationToken).ConfigureAwait(false);
        if (!plan.IsSuccess)
        {
            return plan.Error;
        }

        if (!RecordVersions.Matches(plan.Value.Version, held.Version))
        {
            return RecordVersions.Conflict;
        }

        var draft = await scopes.DraftAsync(input with { AssetType = plan.Value.AssetType, AssetId = plan.Value.AssetId }, plan.Value, cancellationToken).ConfigureAwait(false);
        var revised = draft.IsSuccess ? plan.Value.Revise(access.Me, draft.Value) : draft.Error;
        return revised.IsSuccess ? await SavedAsync(plan.Value, cancellationToken).ConfigureAwait(false) : revised.Error;
    }

    public async Task<Result<PreventivePlan>> ArchiveAsync(PlanId id, CancellationToken cancellationToken)
    {
        var plan = await KeptAsync(id, cancellationToken).ConfigureAwait(false);
        var archived = plan.IsSuccess ? plan.Value.Archive(access.Me) : plan.Error;
        return archived.IsSuccess ? await SavedAsync(plan.Value, cancellationToken).ConfigureAwait(false) : archived.Error;
    }

    private async Task<Result<PreventivePlan>> KeptAsync(PlanId id, CancellationToken cancellationToken)
    {
        var plan = await GetAsync(id, cancellationToken).ConfigureAwait(false);
        return plan.IsSuccess && !access.Keeps(plan.Value) ? Forbidden : plan;
    }

    private async Task<Result<PreventivePlan>> SavedAsync(PreventivePlan plan, CancellationToken cancellationToken) =>
        await store.TrySaveAsync(plan, cancellationToken).ConfigureAwait(false) && await baselines.EnsureAsync(plan, cancellationToken).ConfigureAwait(false) ? plan : PlanChangedMeanwhile;

    public static readonly Error PlanChangedMeanwhile = Error.Conflict("maintenance.plan_changed", "The plan was changed meanwhile: open it again.");
}
