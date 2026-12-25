using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Maintenance.Domain;

public readonly record struct WorkOrderId(Guid Value) : IEntityId<WorkOrderId>
{
    public static WorkOrderId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

public enum WorkOrderType
{
    Preventive = 1,
    Corrective = 2,
    Inspection = 3,
    Replacement = 4,
}

public enum WorkOrderPriority
{
    Low = 1,
    Normal = 2,
    High = 3,
    Urgent = 4,
}

public enum WorkOrderStatus
{
    Requested = 1,
    Approved = 2,
    Scheduled = 3,
    InProgress = 4,
    Completed = 5,
    Verified = 6,
    Closed = 7,
    Cancelled = 8,
}

/// <summary>A line of the work order's checklist.</summary>
public sealed record WorkTask(string Title, bool Done);

/// <summary>When the work is planned, and who does it (the mechanics' subjects, as the sign-in gives them).</summary>
public sealed record WorkPlan(DateTimeOffset Start, DateTimeOffset End, IReadOnlyList<string> Mechanics);

/// <summary>The part a replacement takes off, and the catalogue part it puts on; the mechanic flow acts on it (P4.7).</summary>
public sealed record PartToReplace(Guid InstallationId, Guid? ComponentTypeId);

/// <summary>Hours a mechanic worked.</summary>
public sealed record LabourLine(string Mechanic, decimal Hours);

/// <summary>A part used, in words until Phase 5 has a stock.</summary>
public sealed record PartLine(string Name, decimal Quantity);

/// <summary>What is asked for a work order (US-P4-MNT-08 AC2).</summary>
public sealed record WorkRequest
{
    public required Guid AssetId { get; init; }

    public required string AssetCode { get; init; }

    public required Guid SiteId { get; init; }

    public required WorkOrderType Type { get; init; }

    public required WorkOrderPriority Priority { get; init; }

    public required string Description { get; init; }

    /// <summary>The machine has to stop for it.</summary>
    public required bool DowntimeRequired { get; init; }

    public required IReadOnlyList<string> Tasks { get; init; }

    public PartToReplace? Replacement { get; init; }

    /// <summary>The task of a preventive plan this work order is the round of, when a plan made it (US-P4-MNT-07).</summary>
    public Guid? PlanTaskId { get; init; }

    /// <summary>The machine stopped because of it: a breakdown reported from the tablet (US-P4-MNT-08 AC3).</summary>
    public bool MachineStopped { get; init; }

    /// <summary>When the operator saw the machine stop (the breakdown's time): where its downtime starts.</summary>
    public DateTimeOffset? StoppedAt { get; init; }

    /// <summary>The photos of the evidence, as <c>sha256:</c> references (a breakdown's photo).</summary>
    public IReadOnlyList<string> Photos { get; init; } = [];
}

/// <summary>A work order's place in the company's numbering, and what is asked.</summary>
public sealed record NewWorkOrder
{
    public required TenantId Tenant { get; init; }

    public required int Year { get; init; }

    public required int Sequence { get; init; }

    public required WorkRequest Request { get; init; }

    /// <summary>The ID the work order takes when the request has one of its own: a record the tablet signed, so that sending it again finds it.</summary>
    public Guid? Id { get; init; }
}

/// <summary>A step asked on a work order: <c>approve</c>, <c>schedule</c>, <c>start</c>, <c>complete</c>, <c>verify</c>, <c>rework</c>, <c>close</c> or <c>cancel</c>.</summary>
public sealed record WorkStep(string Action, string? Reason, WorkPlan? Plan)
{
    /// <summary>When the work was really started or completed, where a signed record says so; else it is now.</summary>
    public DateTimeOffset? At { get; init; }
}

/// <summary>What was done, as the mechanic tells it: the checklist lines done (by position), the hours and the parts.</summary>
public sealed record WorkReport
{
    public required IReadOnlyList<int> DoneTasks { get; init; }

    public required IReadOnlyList<LabourLine> Labour { get; init; }

    public required IReadOnlyList<PartLine> Parts { get; init; }
}

[EventType("maintenance.workorder_requested.v1")]
[AuditSubject("work_order", nameof(WorkOrderId), Site = nameof(SiteId))]
public sealed record WorkOrderRequested(Guid WorkOrderId, Guid SiteId, WorkRequest Request, string Number, string? Actor) : DomainEvent;

[EventType("maintenance.workorder_changed.v1")]
[AuditSubject("work_order", nameof(WorkOrderId), Site = nameof(SiteId))]
public sealed record WorkOrderChanged(Guid WorkOrderId, Guid SiteId, string Status, string? Note, string? Actor) : DomainEvent
{
    /// <summary>What a notice names: the work order's number and its machine.</summary>
    public required string Number { get; init; }

    public required string AssetCode { get; init; }

    /// <summary>The sign-in subjects the work is planned for: the people a scheduling notice is for.</summary>
    public IReadOnlyList<string> Planned { get; init; } = [];
}

[EventType("maintenance.workorder_reported.v1")]
[AuditSubject("work_order", nameof(WorkOrderId), Site = nameof(SiteId))]
public sealed record WorkOrderReported(Guid WorkOrderId, Guid SiteId, decimal LabourHours, int PartLines, string? Actor) : DomainEvent;

/// <summary>
/// One piece of maintenance work on one machine, from the request to its closing (US-P4-MNT-08). Tenant-owned (RLS),
/// never deleted: a cancelled work order stays.
/// </summary>
public sealed partial class WorkOrder : AggregateRoot<WorkOrderId>, ITenantOwned
{
    public const int DescriptionMaxLength = 1000;

    public const int TitleMaxLength = 200;

    public const int MaxTasks = 50;

    public const int MaxMechanics = 10;

    public static readonly Error DescriptionInvalid =
        Error.Validation("maintenance.workorder_description_invalid", $"Say what is to be done, in {DescriptionMaxLength} characters at most.");

    public static readonly Error TasksInvalid =
        Error.Validation("maintenance.workorder_tasks_invalid", $"At most {MaxTasks} tasks, each of {TitleMaxLength} characters at most.");

    public static readonly Error PartRequired =
        Error.Validation("maintenance.workorder_part_required", "A replacement names the fitted part to take off.");

    public static readonly Error ActionInvalid = Error.Validation(
        "maintenance.workorder_action_invalid", "The action is approve, schedule, start, complete, verify, rework, close or cancel.");

    public static readonly Error ReasonRequired =
        Error.Validation("maintenance.workorder_reason_required", $"Say why, in {DescriptionMaxLength} characters at most.");

    public static readonly Error PlanInvalid = Error.Validation(
        "maintenance.workorder_plan_invalid", $"Plan a start before an end, and one to {MaxMechanics} mechanics.");

    public static readonly Error ReportInvalid =
        Error.Validation("maintenance.workorder_report_invalid", "The tasks, hours and parts of the report are not valid.");

    public static readonly Error StepRefused =
        Error.Conflict("maintenance.workorder_step_refused", "The work order cannot do this from the state it is in.");

    public static readonly Error TasksOpen = Error.Conflict("maintenance.workorder_tasks_open", "Every task has to be done first.");

    /// <summary>Each action: the states it starts from and the state it leads to.</summary>
    private static readonly Dictionary<string, (WorkOrderStatus[] From, WorkOrderStatus To)> Steps = new(StringComparer.Ordinal)
    {
        ["approve"] = ([WorkOrderStatus.Requested], WorkOrderStatus.Approved),
        ["schedule"] = ([WorkOrderStatus.Approved, WorkOrderStatus.Scheduled], WorkOrderStatus.Scheduled),
        ["start"] = ([WorkOrderStatus.Scheduled], WorkOrderStatus.InProgress),
        ["complete"] = ([WorkOrderStatus.InProgress], WorkOrderStatus.Completed),
        ["verify"] = ([WorkOrderStatus.Completed], WorkOrderStatus.Verified),
        ["rework"] = ([WorkOrderStatus.Completed], WorkOrderStatus.InProgress),
        ["close"] = ([WorkOrderStatus.Verified], WorkOrderStatus.Closed),
        ["cancel"] = ([WorkOrderStatus.Requested, WorkOrderStatus.Approved, WorkOrderStatus.Scheduled], WorkOrderStatus.Cancelled),
    };

    private WorkOrder(WorkOrderId id, NewWorkOrder order)
        : base(id)
    {
        TenantId = order.Tenant;
        Year = order.Year;
        Sequence = order.Sequence;
        SiteId = order.Request.SiteId;
        AssetId = order.Request.AssetId;
        AssetCode = order.Request.AssetCode;
        Type = order.Request.Type;
        Priority = order.Request.Priority;
        Description = order.Request.Description;
        DowntimeRequired = order.Request.DowntimeRequired;
        Replacement = order.Request.Replacement;
        Tasks = [.. order.Request.Tasks.Select(title => new WorkTask(title, false))];
        Status = WorkOrderStatus.Requested;
        PlanTaskId = order.Request.PlanTaskId;
        MachineStopped = order.Request.MachineStopped;
        StoppedAt = order.Request.StoppedAt;
        Photos = order.Request.Photos;
    }

    // EF Core
    private WorkOrder()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public int Year { get; private set; }

    public int Sequence { get; private set; }

    public Guid SiteId { get; private set; }

    public Guid AssetId { get; private set; }

    /// <summary>The machine's code as it was when the work was asked for.</summary>
    public string AssetCode { get; private set; } = "";

    public WorkOrderType Type { get; private set; }

    public WorkOrderPriority Priority { get; private set; }

    public string Description { get; private set; } = "";

    public bool DowntimeRequired { get; private set; }

    /// <summary>The machine stopped when this was reported (a breakdown from the tablet); P4.8 reads it for the downtime.</summary>
    public bool MachineStopped { get; private set; }

    /// <summary>When the operator saw it stop; null for any other work order.</summary>
    public DateTimeOffset? StoppedAt { get; private set; }

    /// <summary>When the work first started: a rework does not move it.</summary>
    public DateTimeOffset? StartedAt { get; private set; }

    /// <summary>The photos reported with the request, as <c>sha256:</c> references.</summary>
    public IReadOnlyList<string> Photos { get; private set; } = [];

    public PartToReplace? Replacement { get; private set; }

    public IReadOnlyList<WorkTask> Tasks { get; private set; } = [];

    public WorkPlan? Plan { get; private set; }

    public IReadOnlyList<LabourLine> Labour { get; private set; } = [];

    public IReadOnlyList<PartLine> Parts { get; private set; } = [];

    public WorkOrderStatus Status { get; private set; }

    /// <summary>The task of a preventive plan this work order is the round of; null for any other.</summary>
    public Guid? PlanTaskId { get; private set; }

    /// <summary>When the work was last completed (a plan counts its interval from the accepted one).</summary>
    public DateTimeOffset? CompletedAt { get; private set; }

    /// <summary>When it was cancelled: for a work order a plan made, the round is skipped.</summary>
    public DateTimeOffset? CancelledAt { get; private set; }

    /// <summary>Why it was cancelled, or sent back for rework.</summary>
    public string? Reason { get; private set; }

    public string? RequestedBy { get; private set; }

    public DateTimeOffset RequestedAt { get; private set; }

    /// <summary>When the work order last changed: the tablets' pull reads the changes since their cursor by it.</summary>
    public DateTimeOffset ChangedAt { get; private set; }

    public uint Version { get; private set; }

    /// <summary>The number the company sees, such as OT-2026-0007.</summary>
    public string Number => $"OT-{Year}-{Sequence:0000}";

    public static Result<WorkOrder> Request(Doer by, NewWorkOrder order)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(order);
        if (Invalid(order.Request) is { } error)
        {
            return error;
        }

        var now = by.Clock.GetUtcNow();
        var made = new WorkOrder(order.Id is { } own ? new WorkOrderId(own) : EntityId.New<WorkOrderId>(by.Clock), order) { RequestedBy = by.Actor, RequestedAt = now, ChangedAt = now };
        made.Raise(new WorkOrderRequested(made.Id.Value, made.SiteId, order.Request, made.Number, by.Actor) { OccurredAt = now });
        return made;
    }

    public Result<bool> Take(Doer by, WorkStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (!Steps.TryGetValue(step.Action, out var allowed))
        {
            return ActionInvalid;
        }

        if (!allowed.From.Contains(Status))
        {
            return StepRefused;
        }

        if (Refused(step) is { } error)
        {
            return error;
        }

        Plan = step.Plan ?? Plan;
        Reason = step.Reason?.Trim() ?? Reason;
        Status = allowed.To;
        Stamp(by, step.At);
        Changed(by, step.Reason?.Trim());
        return true;
    }

    /// <summary>The machine will stop for it after all: it was put on a planned stop. Before the work starts only.</summary>
    public Result<bool> RequireDowntime(Doer by)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (Status is not (WorkOrderStatus.Requested or WorkOrderStatus.Approved or WorkOrderStatus.Scheduled))
        {
            return StepRefused;
        }

        if (!DowntimeRequired)
        {
            DowntimeRequired = true;
            Changed(by, null);
        }

        return true;
    }

    /// <summary>Replaces what was done so far; while the work is in progress only.</summary>
    public Result<bool> Report(Doer by, WorkReport report)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(report);
        if (Status != WorkOrderStatus.InProgress)
        {
            return StepRefused;
        }

        if (!Reportable(report))
        {
            return ReportInvalid;
        }

        Tasks = [.. Tasks.Select((task, at) => task with { Done = report.DoneTasks.Contains(at) })];
        Labour = [.. report.Labour];
        Parts = [.. report.Parts.Select(p => p with { Name = p.Name.Trim() })];
        ChangedAt = by.Clock.GetUtcNow();
        Raise(new WorkOrderReported(Id.Value, SiteId, Labour.Sum(l => l.Hours), Parts.Count, by.Actor) { OccurredAt = by.Clock.GetUtcNow() });
        return true;
    }

    private static Error? Invalid(WorkRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Description) || request.Description.Trim().Length > DescriptionMaxLength)
        {
            return DescriptionInvalid;
        }

        if (!TasksFit(request.Tasks))
        {
            return TasksInvalid;
        }

        return request.Type == WorkOrderType.Replacement && request.Replacement is null ? PartRequired : null;
    }

    private static bool TasksFit(IReadOnlyList<string> tasks) =>
        tasks.Count <= MaxTasks && tasks.All(t => !string.IsNullOrWhiteSpace(t) && t.Trim().Length <= TitleMaxLength);

    /// <summary>What a step lacks: a reason, a plan, or tasks left undone.</summary>
    private Error? Refused(WorkStep step) => step.Action switch
    {
        "cancel" or "rework" => string.IsNullOrWhiteSpace(step.Reason) || step.Reason.Trim().Length > DescriptionMaxLength ? ReasonRequired : null,
        "schedule" => Planned(step.Plan) ? null : PlanInvalid,
        "complete" => Tasks.All(t => t.Done) ? null : TasksOpen,
        _ => null,
    };

    private static bool Planned(WorkPlan? plan) =>
        plan is not null && plan.End > plan.Start && plan.Mechanics.Count is > 0 and <= MaxMechanics && plan.Mechanics.All(Named) && plan.Mechanics.Distinct().Count() == plan.Mechanics.Count;

    private static bool Named(string who) => !string.IsNullOrWhiteSpace(who) && who.Length <= TitleMaxLength;

    private bool Reportable(WorkReport report) => report.DoneTasks.All(at => at >= 0 && at < Tasks.Count) && LabourFits(report.Labour) && PartsFit(report.Parts);

    private static bool LabourFits(IReadOnlyList<LabourLine> labour) =>
        labour.Count <= MaxMechanics && labour.All(l => l.Hours is > 0 and <= 1000 && Named(l.Mechanic));

    private static bool PartsFit(IReadOnlyList<PartLine> parts) =>
        parts.Count <= MaxTasks && parts.All(p => Named(p.Name) && p.Quantity > 0);

    private void Stamp(Doer by, DateTimeOffset? at)
    {
        var now = by.Clock.GetUtcNow();
        StartedAt = Status == WorkOrderStatus.InProgress ? StartedAt ?? at ?? now : StartedAt;
        CompletedAt = Status == WorkOrderStatus.Completed ? at ?? now : CompletedAt;
        CancelledAt = Status == WorkOrderStatus.Cancelled ? now : CancelledAt;
    }

    private void Changed(Doer by, string? note)
    {
        ChangedAt = by.Clock.GetUtcNow();
        Raise(new WorkOrderChanged(Id.Value, SiteId, Status.ToString().ToLowerInvariant(), note, by.Actor)
        {
            OccurredAt = by.Clock.GetUtcNow(),
            Number = Number,
            AssetCode = AssetCode,
            Planned = Plan?.Mechanics ?? [],
        });
    }
}
