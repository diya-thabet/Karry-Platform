using Karry.Modules.Assets.Contracts;
using Karry.Modules.Maintenance.Domain;

namespace Karry.Modules.Maintenance.Application;

/// <summary>A machine a plan applies to, with the kinds of meter it has in service.</summary>
public sealed record PlanMachine(AssetSummary Machine, IReadOnlySet<string> MeterKinds);

/// <summary>The machines a plan is for: those of its type, or its own machine, with their meters.</summary>
public sealed class PlanMachines(IAssetDirectory assets, IMeterDirectory meters)
{
    public async Task<IReadOnlyList<PlanMachine>> OfAsync(PreventivePlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var found = plan.AssetId is { } id
            ? (await assets.FindAsync(id, cancellationToken).ConfigureAwait(false)) is { Disposed: false } one ? [one] : []
            : await assets.OfTypeAsync(plan.AssetType ?? "", cancellationToken).ConfigureAwait(false);
        var result = new List<PlanMachine>();
        foreach (var machine in found)
        {
            var kinds = (await meters.OfAssetAsync(machine.AssetId, cancellationToken).ConfigureAwait(false)).Where(m => m.Status != "replaced").Select(m => m.Kind);
            result.Add(new PlanMachine(machine, kinds.ToHashSet(StringComparer.Ordinal)));
        }

        return result;
    }
}
