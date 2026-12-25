using Karry.Modules.FieldOps.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>What the wear chart of one fitted part draws.</summary>
public sealed record PartWear
{
    public required Installation Part { get; init; }

    /// <summary>The rating charted: the one that runs out first, else the first that has a figure.</summary>
    public required LifeEstimate Charted { get; init; }

    public required RemainingLife Remaining { get; init; }

    public required DateOnly Today { get; init; }

    /// <summary>Empty when nothing is known to have been used.</summary>
    public required IReadOnlyList<WearPoint> History { get; init; }

    /// <summary>The last day to order its replacement; null without a figure of days left.</summary>
    public DateOnly? OrderBy { get; init; }
}

/// <summary>The lead time and the buffer a part's order date is counted with: the procurement alert's own.</summary>
public sealed class OrderDates(IComponentStore catalog, IAlertStore settings)
{
    // Read once per request: the outlook asks for every fitted part.
    private int? buffer;
    private Dictionary<Guid, ComponentSheet>? sheets;

    public async Task<DateOnly?> OfAsync(Installation part, int? daysLeft, DateOnly today, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (daysLeft is not { } days || days >= RemainingLife.FarthestDays)
        {
            return null;
        }

        buffer ??= (await settings.SettingsAsync(cancellationToken).ConfigureAwait(false))?.BufferDays ?? Procurement.DefaultBufferDays;
        sheets ??= (await catalog.ListAsync(includeArchived: true, cancellationToken).ConfigureAwait(false)).ToDictionary(t => t.Id.Value, t => t.Sheet);
        var lead = sheets.GetValueOrDefault(part.Part.ComponentTypeId)?.LeadTimeDays ?? 0;
        return new Supply { DaysLeft = days, LeadTimeDays = lead, BufferDays = buffer.Value }.OrderBy(today);
    }
}

/// <summary>US-P4-ANA-01 AC1: the history, the projection and the order date of one part still on a machine.</summary>
public sealed class PartTrajectories(IInstallationStore installations, MachineRegistry registry, LifeForecaster forecaster, TrajectoryFacts facts)
{
    public async Task<Result<PartWear>> OfAsync(InstallationId id, CancellationToken cancellationToken)
    {
        var part = await installations.FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (part is null || part.RemovedAt is not null)
        {
            return InstallationOperations.NotFound;
        }

        var machine = await registry.SeenAsync(part.AssetId, cancellationToken).ConfigureAwait(false);
        if (!machine.IsSuccess)
        {
            return InstallationOperations.NotFound;
        }

        var parts = new MachineParts(registry.SiteOf(machine.Value), Priceable: false, [part]);
        var lives = await forecaster.OfAsync(part.AssetId, parts, cancellationToken).ConfigureAwait(false);
        return await facts.OfAsync(part, lives[part.Id], cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Adds to a part's remaining life what its chart needs: the days of work behind it and its order date.</summary>
public sealed class TrajectoryFacts(IVerifiedUsage usage, OrderDates orders, PlanDay day)
{
    public async Task<PartWear> OfAsync(Installation part, RemainingLife remaining, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(remaining);
        var charted = remaining.Limiting ?? remaining.Estimates.FirstOrDefault(e => e.Input.Used is not null) ?? remaining.Estimates[0];
        var today = day.Today;
        return new PartWear
        {
            Part = part,
            Charted = charted,
            Remaining = remaining,
            Today = today,
            History = await HistoryAsync(part, charted.Input, cancellationToken).ConfigureAwait(false),
            OrderBy = await orders.OfAsync(part, charted.Days, today, cancellationToken).ConfigureAwait(false),
        };
    }

    private async Task<IReadOnlyList<WearPoint>> HistoryAsync(Installation part, RatedUse use, CancellationToken cancellationToken)
    {
        if (use.Used is not { } used)
        {
            return [];
        }

        var calendar = use.Unit == "days";
        var installed = DateOnly.FromDateTime(part.Part.InstalledAt.UtcDateTime);
        var work = calendar
            ? []
            : await usage.DaysAsync(new MachineMeter(part.AssetId, use.Unit), new DayRange(installed), cancellationToken).ConfigureAwait(false);
        var points = Trajectory.Of(new TrajectoryInput
        {
            Installed = installed,
            Today = day.Today,
            Used = used,
            Work = [.. work.Select(w => new DayAmount(w.Day, w.Amount))],
            FittingEstimated = part.Part.Estimated,
            TodayEstimated = use.Estimated,
        });

        // Calendar days go by one a day: its straight line is exact, not a guess.
        return calendar ? [.. points.Select(p => p with { Estimated = part.Part.Estimated })] : points;
    }
}
