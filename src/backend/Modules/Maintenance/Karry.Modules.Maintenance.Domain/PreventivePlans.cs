using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Domain;

public readonly record struct PlanId(Guid Value) : IEntityId<PlanId>
{
    public static PlanId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>What a plan is for: every machine of a type, or one machine (US-P4-MNT-07 AC1). Exactly one of the two.</summary>
public sealed record PlanScope
{
    public const int TypeMaxLength = 60;

    /// <summary>A code of the type catalogue.</summary>
    public string? AssetType { get; init; }

    public Guid? AssetId { get; init; }

    public bool IsValid() => (AssetType is { Length: > 0 and <= TypeMaxLength } && AssetId is null) || (AssetType is null && AssetId is { } id && id != Guid.Empty);
}

/// <summary>A plan as it is saved: its name, what it is for, the site it is for (a machine's) and its tasks.</summary>
public sealed record PlanDraft
{
    public required string Name { get; init; }

    public required PlanScope Scope { get; init; }

    /// <summary>The site of the machine a plan is for; null for a plan of a type, which is the company's.</summary>
    public Guid? SiteId { get; init; }

    public required IReadOnlyList<PlanTask> Tasks { get; init; }
}

[EventType("maintenance.plan_saved.v1")]
[AuditSubject("preventive_plan", nameof(PlanId))]
public sealed record PlanSaved(Guid PlanId, string Name, int Tasks, bool Archived, string? Actor) : DomainEvent
{
    public Guid? SiteId { get; init; }
}

/// <summary>
/// What is done on machines every so many hours, kilometres or days (US-P4-MNT-07). Tenant-owned (RLS), never deleted:
/// a plan that is no longer used is archived, and stops making work orders; the ones made stay.
/// </summary>
public sealed class PreventivePlan : AggregateRoot<PlanId>, ITenantOwned
{
    public const int NameMaxLength = 120;

    public static readonly Error NameInvalid = Error.Validation("maintenance.plan_name_invalid", $"Give the plan a name of {NameMaxLength} characters at most.");

    public static readonly Error ScopeInvalid =
        Error.Validation("maintenance.plan_scope_invalid", "A plan is for one machine type or for one machine, not both and not neither.");

    public static readonly Error PlanArchived = Error.Conflict("maintenance.plan_archived", "An archived plan cannot be changed.");

    private PreventivePlan(PlanId id, TenantId tenant, PlanScope scope)
        : base(id)
    {
        TenantId = tenant;
        AssetType = scope.AssetType;
        AssetId = scope.AssetId;
    }

    // EF Core
    private PreventivePlan()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public string Name { get; private set; } = "";

    public string? AssetType { get; private set; }

    public Guid? AssetId { get; private set; }

    /// <summary>The site of the machine of a plan for one machine; null for the plan of a type.</summary>
    public Guid? SiteId { get; private set; }

    public IReadOnlyList<PlanTask> Tasks { get; private set; } = [];

    public bool IsArchived { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public uint Version { get; private set; }

    public static Result<PreventivePlan> Create(Doer by, TenantId tenant, PlanDraft draft)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(draft);
        if (!draft.Scope.IsValid())
        {
            return ScopeInvalid;
        }

        var plan = new PreventivePlan(EntityId.New<PlanId>(by.Clock), tenant, draft.Scope) { CreatedAt = by.Clock.GetUtcNow() };
        var saved = plan.Revise(by, draft);
        return saved.IsSuccess ? plan : saved.Error;
    }

    /// <summary>Replaces the name and the tasks; what the plan is for does not change.</summary>
    public Result<bool> Revise(Doer by, PlanDraft draft)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(draft);
        if (IsArchived)
        {
            return PlanArchived;
        }

        var name = draft.Name?.Trim() ?? "";
        if (name.Length is 0 or > NameMaxLength)
        {
            return NameInvalid;
        }

        var tasks = PlanTasks.Checked(draft.Tasks);
        if (!tasks.IsSuccess)
        {
            return tasks.Error;
        }

        Name = name;
        Tasks = [.. tasks.Value.Select(t => t with { Name = t.Name.Trim() })];
        SiteId = AssetId is null ? null : draft.SiteId;
        Saved(by);
        return true;
    }

    public Result<bool> Archive(Doer by)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (IsArchived)
        {
            return false;
        }

        IsArchived = true;
        Saved(by);
        return true;
    }

    private void Saved(Doer by) =>
        Raise(new PlanSaved(Id.Value, Name, Tasks.Count, IsArchived, by.Actor) { OccurredAt = by.Clock.GetUtcNow(), SiteId = SiteId });
}
