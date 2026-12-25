using Karry.Modules.Assets.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>The stops proposed for one machine.</summary>
public sealed record MachineStop(AssetSummary Machine, Guid? SiteId, GroupedStop Stop, IReadOnlyDictionary<Guid, StopCandidate> Candidates);

/// <summary>What has no date, so no stop.</summary>
public sealed record Unplaced(AssetSummary Machine, StopCandidate Candidate);

public sealed record StopPlan(DateOnly Today, IReadOnlyList<MachineStop> Stops, IReadOnlyList<Unplaced> Unplaced);

/// <summary>US-P4-MNT-14: the stops that do several things, computed each time from what is due (<c>grp-1</c>).</summary>
public sealed class StopProposals(TaskCandidates tasks, PartCandidates parts, FittedMachines machines, PlanDay day)
{
    /// <summary>How far ahead things are grouped: the 90 days of the replacement outlook.</summary>
    public const int HorizonDays = 90;

    public static readonly Error ToleranceInvalid = Error.Validation(
        "maintenance.grouping_tolerance_invalid", $"The tolerance is 0 to {Grouping.MaxTolerance} days.");

    /// <summary>Everything of one machine that will need a stop, as it stands now.</summary>
    public async Task<IReadOnlyList<StopCandidate>> CandidatesAsync(FittedMachine machine, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);
        var due = await tasks.AllAsync(day.Today, cancellationToken).ConfigureAwait(false);
        return [.. due.Where(c => c.AssetId == machine.Machine.AssetId), .. await parts.AllAsync(machine, cancellationToken).ConfigureAwait(false)];
    }

    public async Task<Result<StopPlan>> ProposeAsync(int tolerance, CancellationToken cancellationToken)
    {
        if (tolerance is < 0 or > Grouping.MaxTolerance)
        {
            return ToleranceInvalid;
        }

        var today = day.Today;
        var due = (await tasks.AllAsync(today, cancellationToken).ConfigureAwait(false)).ToLookup(c => c.AssetId);
        var stops = new List<MachineStop>();
        var unplaced = new List<Unplaced>();
        foreach (var fitted in await machines.SeenAsync([.. due.Select(g => g.Key)], cancellationToken).ConfigureAwait(false))
        {
            var (machine, site) = fitted;
            var candidates = due[machine.AssetId].Concat(await parts.AllAsync(fitted, cancellationToken).ConfigureAwait(false)).ToList();
            var dated = candidates.Where(c => c.DueInDays <= HorizonDays).ToDictionary(c => c.Id);
            stops.AddRange(Grouping.Of(dated.Values.Select(c => c.ToItem()), tolerance)
                .Where(stop => stop.Items.Count > 1)
                .Select(stop => new MachineStop(machine, site, stop, dated)));
            unplaced.AddRange(candidates.Where(c => c.DueInDays is null).Select(c => new Unplaced(machine, c)));
        }

        return new StopPlan(today, [.. stops.OrderBy(s => s.Stop.InDays).ThenBy(s => s.Machine.Code, StringComparer.Ordinal)], unplaced);
    }
}

/// <summary>A machine and the site it is on now; null when it is on none.</summary>
public sealed record FittedMachine(AssetSummary Machine, Guid? SiteId);

/// <summary>The machines in service that the caller sees: those named, and those with a part on them.</summary>
public sealed class FittedMachines(IAssetDirectory assets, IInstallationStore installations, MachineRegistry registry)
{
    public async Task<IReadOnlyList<FittedMachine>> SeenAsync(IReadOnlyCollection<Guid> named, CancellationToken cancellationToken)
    {
        var fitted = await installations.FittedAsync(null, cancellationToken).ConfigureAwait(false);
        var found = await assets.FindManyAsync([.. named.Union(fitted.Select(i => i.Part.AssetId))], cancellationToken).ConfigureAwait(false);
        return [.. found.Where(m => !m.Disposed && registry.Sees(m)).Select(m => new FittedMachine(m, registry.SiteOf(m)))];
    }
}
