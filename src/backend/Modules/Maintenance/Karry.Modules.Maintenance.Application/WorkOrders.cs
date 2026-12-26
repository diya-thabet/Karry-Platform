using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>What is asked for in a list of work orders.</summary>
public sealed record WorkOrderFilter(WorkOrderStatus? Status, Guid? AssetId)
{
    /// <summary>Only those of these sites; null for every site of the company.</summary>
    public IReadOnlyCollection<Guid>? Sites { get; init; }

    /// <summary>The newest so many.</summary>
    public int Take { get; init; } = 500;
}

/// <summary>The newest work orders, and whether there are older ones left out.</summary>
public sealed record WorkOrderPage(IReadOnlyList<WorkOrder> Items, bool More);

/// <summary>Persistence port of work orders and their numbering (the caller's unit of work, RLS).</summary>
public interface IWorkOrderStore
{
    Task<WorkOrder?> FindAsync(WorkOrderId id, CancellationToken cancellationToken);

    Task<IReadOnlyList<WorkOrder>> ListAsync(WorkOrderFilter filter, CancellationToken cancellationToken);

    /// <summary>The site and request time of every work order not yet done (requested to in progress), uncapped.</summary>
    Task<IReadOnlyList<WaitingWork>> WaitingAsync(CancellationToken cancellationToken);

    /// <summary>The work orders made for these plan tasks, whatever their state.</summary>
    Task<IReadOnlyList<WorkOrder>> OfPlanTasksAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken);

    /// <summary>The next number of the company's year: one more than the highest so far.</summary>
    Task<int> NextSequenceAsync(int year, CancellationToken cancellationToken);

    /// <summary>Saves with its events; false, with nothing saved, when the number was taken or the work order changed meanwhile.</summary>
    Task<bool> TrySaveAsync(WorkOrder order, CancellationToken cancellationToken);
}

/// <summary>The work order a change is for, and the version the person was looking at; null when they do not say (H-C1).</summary>
public readonly record struct HeldWorkOrder(WorkOrderId Id, uint? Version = null);

/// <summary>A work order as asked (US-P4-MNT-08 AC2).</summary>
public sealed record RequestWorkInput
{
    public Guid? AssetId { get; init; }

    /// <summary><c>preventive</c>, <c>corrective</c>, <c>inspection</c> or <c>replacement</c>.</summary>
    public string? Type { get; init; }

    /// <summary><c>low</c>, <c>normal</c> (the default), <c>high</c> or <c>urgent</c>.</summary>
    public string? Priority { get; init; }

    public string? Description { get; init; }

    public bool DowntimeRequired { get; init; }

    public IReadOnlyList<string>? Tasks { get; init; }

    /// <summary>For a replacement: the fitted part to take off, and the catalogue part to put on.</summary>
    public Guid? ReplacesInstallationId { get; init; }

    public Guid? ComponentTypeId { get; init; }
}

public sealed record WorkPlanInput(DateTimeOffset? Start, DateTimeOffset? End, IReadOnlyList<string>? Mechanics);

public sealed record WorkStepInput(string? Action, string? Reason, WorkPlanInput? Plan)
{
    /// <summary>For the verification of a replacement: what to record about the part taken off and the one put on.</summary>
    public ReplacementInput? Replacement { get; init; }
}

public sealed record WorkLabourInput(string? Mechanic, decimal? Hours);

public sealed record WorkPartInput(string? Name, decimal? Quantity);

/// <summary>What the work cost, as given; all of it the sensitive field <c>maintenance.workorders.cost</c>.</summary>
public sealed record WorkCostsInput
{
    [Sensitive(MaintenancePermissions.WorkOrderCostField)]
    public string? Currency { get; init; }

    [Sensitive(MaintenancePermissions.WorkOrderCostField)]
    public decimal? LabourRate { get; init; }

    [Sensitive(MaintenancePermissions.WorkOrderCostField)]
    public decimal? PartsCost { get; init; }

    [Sensitive(MaintenancePermissions.WorkOrderCostField)]
    public decimal? ExternalCost { get; init; }
}

public sealed record WorkReportInput(IReadOnlyList<int>? DoneTasks, IReadOnlyList<WorkLabourInput>? Labour, IReadOnlyList<WorkPartInput>? Parts);

/// <summary>US-P4-MNT-08: work orders, site by site, each step in the ledger under a person's name.</summary>
/// <summary>The mechanics a work order names, and those it may be planned for.</summary>
public sealed record WorkMechanicsView(IReadOnlyList<WorkPerson> Planned, IReadOnlyList<WorkPerson> Candidates);

public sealed partial class WorkOrderOperations(
    IWorkOrderStore store, WorkRequests requests, WorkOrderAccess access, WorkMechanics mechanics, InstallationOperations installations)
{
    private const int Attempts = 5;

    public static readonly Error NotFound = Error.NotFound("maintenance.workorder_not_found", "No such work order on your sites.");

    public static readonly Error MachineRetired = Error.Validation("maintenance.workorder_machine_retired", "The machine is retired.");

    public static readonly Error NumberBusy = Error.Conflict("maintenance.workorder_number_busy", "Another work order was made at the same moment: ask again.");

    /// <summary>The newest work orders of the sites the caller sees.</summary>
    public async Task<WorkOrderPage> ListAsync(WorkOrderFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var seen = access.Seeing;
        var found = await store.ListAsync(filter with { Sites = seen.TenantWide ? null : seen.Sites, Take = filter.Take + 1 }, cancellationToken).ConfigureAwait(false);
        return new WorkOrderPage([.. found.Take(filter.Take)], found.Count > filter.Take);
    }

    /// <summary>US-P4-ANA-02: the work waiting on the sites the caller sees (or on the one asked), by how long ago it was asked.</summary>
    public async Task<Backlog> BacklogAsync(Guid? siteId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var seen = access.Seeing;
        var waiting = await store.WaitingAsync(cancellationToken).ConfigureAwait(false);
        return Backlog.Of(waiting.Where(w => seen.CoversSite(w.SiteId) && (siteId is null || w.SiteId == siteId)).Select(w => w.RequestedAt), now);
    }

    public async Task<Result<WorkOrder>> GetAsync(WorkOrderId id, CancellationToken cancellationToken)
    {
        var order = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        return order is not null && access.Seeing.CoversSite(order.SiteId) ? order : NotFound;
    }

    public async Task<Result<WorkOrder>> RequestAsync(RequestWorkInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var asked = await requests.ReadAsync(input, cancellationToken).ConfigureAwait(false);
        if (!asked.IsSuccess)
        {
            return asked.Error;
        }

        return await RaiseAsync(asked.Value, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Numbers and saves a request already checked.</summary>
    internal async Task<Result<WorkOrder>> RaiseAsync(WorkRequest request, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var made = WorkOrder.Request(access.Me, await access.NumberedAsync(store, request, cancellationToken).ConfigureAwait(false));
            if (!made.IsSuccess || await store.TrySaveAsync(made.Value, cancellationToken).ConfigureAwait(false))
            {
                return made;
            }
        }

        return NumberBusy;
    }

    public async Task<Result<WorkOrder>> ActAsync(WorkOrderId id, WorkStepInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var step = new WorkStep(input.Action?.Trim().ToLowerInvariant() ?? "", input.Reason, PlanOf(input.Plan));
        if (await RefusalAsync(id, step, input, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        return await ChangeAsync(new HeldWorkOrder(id), step.Action, order => order.Take(access.Me, step), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What stands against the step outside the work order itself: its people, its machine or its parts.</summary>
    private async Task<Error?> RefusalAsync(WorkOrderId id, WorkStep step, WorkStepInput input, CancellationToken cancellationToken) => step.Action switch
    {
        "schedule" => await PlanRefusalAsync(id, step, cancellationToken).ConfigureAwait(false),
        "start" => await StartRefusalAsync(id, cancellationToken).ConfigureAwait(false),
        "verify" => await ReplacementRefusalAsync(id, input, cancellationToken).ConfigureAwait(false),
        _ => null,
    };

    /// <summary>Work does not start on a machine retired since it was asked for. What a mechanic signed on a tablet is still taken.</summary>
    private async Task<Error?> StartRefusalAsync(WorkOrderId id, CancellationToken cancellationToken)
    {
        var order = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        return order is null || access.Refused(order, "start") is not null
            ? null
            : await requests.MachineRefusalAsync(order.AssetId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Marks a work order as stopping the machine, for one put on a planned stop.</summary>
    internal async Task<Result<WorkOrder>> StopMachineAsync(WorkOrderId id, CancellationToken cancellationToken) =>
        await ChangeAsync(new HeldWorkOrder(id), "schedule", order => order.RequireDowntime(access.Me), cancellationToken).ConfigureAwait(false);

    public async Task<Result<WorkOrder>> ReportAsync(HeldWorkOrder held, WorkReportInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var report = input.ToReport();
        return await ChangeAsync(held, "report", order => order.Report(access.Me, report), cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<WorkOrder>> CostAsync(HeldWorkOrder held, WorkCostsInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var costs = input.ToCosts();
        return await ChangeAsync(held, WorkOrderAccess.Costing, order => order.Cost(access.Me, costs), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The mechanics a plan names, when each may do work where the work order is.</summary>
    private async Task<Error?> PlanRefusalAsync(WorkOrderId id, WorkStep step, CancellationToken cancellationToken)
    {
        if (step is not { Action: "schedule", Plan: { } plan })
        {
            return null;
        }

        var order = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        return order is null || access.Refused(order, step.Action) is not null
            ? null
            : await mechanics.RefusalAsync(plan.Mechanics, order.SiteId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Who the work order's plan names, and, for a planner, who else it may be planned for.</summary>
    public async Task<Result<WorkMechanicsView>> MechanicsAsync(WorkOrderId id, CancellationToken cancellationToken)
    {
        var found = await GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        var order = found.Value;
        return new WorkMechanicsView(
            await mechanics.NamedAsync(order.Plan?.Mechanics ?? [], cancellationToken).ConfigureAwait(false),
            access.MayManage(order) ? await mechanics.CandidatesAsync(order.SiteId, cancellationToken).ConfigureAwait(false) : []);
    }

    private static WorkPlan? PlanOf(WorkPlanInput? plan) =>
        plan is { Start: { } start, End: { } end } ? new WorkPlan(start, end, [.. (plan.Mechanics ?? []).Select(m => m.Trim())]) : null;

    private async Task<Result<WorkOrder>> ChangeAsync(
        HeldWorkOrder held, string action, Func<WorkOrder, Result<bool>> change, CancellationToken cancellationToken)
    {
        var order = await store.FindAsync(held.Id, cancellationToken).ConfigureAwait(false);
        if (access.Refused(order, action) is { } refused)
        {
            return refused;
        }

        if (!RecordVersions.Matches(order!.Version, held.Version))
        {
            return RecordVersions.Conflict;
        }

        var changed = change(order);
        if (!changed.IsSuccess)
        {
            return changed.Error;
        }

        var saved = !changed.Value || await store.TrySaveAsync(order, cancellationToken).ConfigureAwait(false);
        return saved ? order : WorkOrder.StepRefused;
    }
}
