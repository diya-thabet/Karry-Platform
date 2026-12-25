using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Application;

/// <summary>A plan task or a fitted part of one machine that will need a stop.</summary>
public sealed record StopCandidate
{
    public const string Task = "task";

    public const string Part = "part";

    public required Guid AssetId { get; init; }

    public required string Kind { get; init; }

    /// <summary>The plan task's or the installation's ID.</summary>
    public required Guid Id { get; init; }

    public required string Name { get; init; }

    /// <summary>Null when no date can be given; <see cref="Why"/> then says why.</summary>
    public int? DueInDays { get; init; }

    public string? Why { get; init; }

    public int? LifeDays { get; init; }

    public int? Minutes { get; init; }

    /// <summary>The work order already asked for it and not yet scheduled, to be reused.</summary>
    public Guid? WorkOrder { get; init; }

    /// <summary>What a work order for it says, when none was asked yet.</summary>
    public string Description { get; init; } = "";

    public IReadOnlyList<string> Checklist { get; init; } = [];

    /// <summary>The catalogue part a replacement puts on.</summary>
    public Guid? ComponentTypeId { get; init; }

    public StopItem ToItem() => new(Id, DueInDays ?? 0, LifeDays, Minutes);
}

/// <summary>The plan tasks that will need a stop: dated by days left or by use left at the machine's daily rate.</summary>
public sealed class TaskCandidates(IPlanStore plans, DueBoard board, MachineWork work, IWorkOrderStore orders)
{
    public const string NoUsage = "no_usage";

    public async Task<IReadOnlyList<StopCandidate>> AllAsync(DateOnly today, CancellationToken cancellationToken)
    {
        var all = await plans.ListAsync(withArchived: false, cancellationToken).ConfigureAwait(false);
        var found = new List<StopCandidate>();
        foreach (var item in (await board.OfAsync(all, today, cancellationToken).ConfigureAwait(false)).Where(i => i.Due.State != DueState.NotApplicable))
        {
            if (!await TakenAsync(item.OpenWorkOrder, cancellationToken).ConfigureAwait(false))
            {
                found.Add(await OfAsync(item, cancellationToken).ConfigureAwait(false));
            }
        }

        return found;
    }

    /// <summary>Whether its work order is already planned: then the stop is decided.</summary>
    private async Task<bool> TakenAsync(Guid? workOrder, CancellationToken cancellationToken) =>
        workOrder is { } id
        && await orders.FindAsync(new WorkOrderId(id), cancellationToken).ConfigureAwait(false) is { Status: not (WorkOrderStatus.Requested or WorkOrderStatus.Approved) };

    private async Task<StopCandidate> OfAsync(DueItem item, CancellationToken cancellationToken)
    {
        var interval = item.Task.Interval;
        var assetId = item.Machine.Machine.AssetId;
        decimal? rate = null;
        if (interval.Unit is { } unit && item.Due.UseLeft is not null)
        {
            rate = (await work.RateAsync(assetId, unit, cancellationToken).ConfigureAwait(false)).PerDay;
        }

        var byUse = rate is > 0 ? (int?)Math.Floor(item.Due.UseLeft!.Value / rate.Value) : null;
        var due = Sooner(item.Due.DaysLeft, byUse);
        return new StopCandidate
        {
            AssetId = assetId,
            Kind = StopCandidate.Task,
            Id = item.Task.Id,
            Name = item.Task.Name,
            DueInDays = due,
            Why = due is null ? NoUsage : null,
            LifeDays = Sooner(interval.Days, rate is > 0 && interval.Use is { } use ? (int)Math.Floor(use / rate.Value) : null),
            Minutes = item.Task.EstimatedMinutes,
            WorkOrder = item.OpenWorkOrder,
            Description = PreventiveWork.DescriptionOf(item),
            Checklist = item.Task.Checklist,
        };
    }

    private static int? Sooner(int? a, int? b) => a is null || b < a ? b ?? a : a;
}

/// <summary>A part still on a machine, its remaining life, and the open work order replacing it, if any.</summary>
public sealed record DatedPart(Installation Part, RemainingLife Life, WorkOrder? Replacing)
{
    /// <summary>Whether its replacement is already scheduled or under way.</summary>
    public bool Planned => Replacing is not null && IsPlanned(Replacing);

    public static bool IsPlanned(WorkOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return order.Status is not (WorkOrderStatus.Requested or WorkOrderStatus.Approved);
    }
}

/// <summary>The fitted parts that will need a stop, dated by their remaining life (<c>rul-2</c>).</summary>
public sealed class PartCandidates(IInstallationStore installations, LifeForecaster forecaster, IWorkOrderStore orders)
{
    public async Task<IReadOnlyList<StopCandidate>> AllAsync(FittedMachine machine, CancellationToken cancellationToken) =>
        [.. (await DatedAsync(machine, cancellationToken).ConfigureAwait(false))
            .Where(p => !p.Planned)
            .Select(p => Of(p.Part, p.Life) with { WorkOrder = p.Replacing?.Id.Value })];

    /// <summary>
    /// Every part on the machine with its remaining life and the work order replacing it: the one dating of the stops and
    /// of the replacement outlook. The site gives the working days a failed meter is estimated over.
    /// </summary>
    public async Task<IReadOnlyList<DatedPart>> DatedAsync(FittedMachine machine, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);
        var assetId = machine.Machine.AssetId;
        var fitted = await installations.FittedAsync(assetId, cancellationToken).ConfigureAwait(false);
        var lives = await forecaster.OfAsync(assetId, new MachineParts(machine.SiteId, Priceable: false, fitted), cancellationToken).ConfigureAwait(false);
        var work = await orders.ListAsync(new WorkOrderFilter(null, assetId), cancellationToken).ConfigureAwait(false);
        var replacing = work.Where(o => o.Replacement is not null && o.Status is not (WorkOrderStatus.Closed or WorkOrderStatus.Cancelled))
            .ToLookup(o => o.Replacement!.InstallationId);

        // A planned one, if any, comes first: it decides when the part is replaced.
        return [.. fitted.Select(i => new DatedPart(i, lives[i.Id], replacing[i.Id.Value].OrderByDescending(DatedPart.IsPlanned).FirstOrDefault()))];
    }

    private static StopCandidate Of(Installation part, RemainingLife life)
    {
        var limiting = life.Limiting;
        return new StopCandidate
        {
            AssetId = part.Part.AssetId,
            Kind = StopCandidate.Part,
            Id = part.Id.Value,
            Name = $"{part.Part.PartName} · {part.Part.Position}",
            DueInDays = limiting?.Days,
            Why = limiting is null ? life.Estimates.Select(e => e.Why).FirstOrDefault(why => why is not null) : null,
            LifeDays = limiting is null ? null : WholeLife(limiting.Input),
            Description = $"{part.Part.PartName} · {part.Part.Position}",
            ComponentTypeId = part.Part.ComponentTypeId,
        };
    }

    /// <summary>The rated life in days: the rating itself for calendar life, else the rating at the daily rate.</summary>
    private static int? WholeLife(RatedUse use) =>
        use.Unit == "days" ? (int)use.Rating : use.Rate?.PerDay is > 0 and var rate ? (int)Math.Floor(use.Rating / rate) : null;
}
