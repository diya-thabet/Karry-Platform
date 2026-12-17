using Karry.BuildingBlocks.Entitlements;
using Karry.Modules.FieldOps.Contracts;
using Karry.SharedKernel.Entitlements;

namespace Karry.Modules.Maintenance.Application;

/// <summary>What a company without maintenance already has that maintenance would work from.</summary>
public sealed record Preview(long Machines, decimal OperatingHours, DateOnly Since);

/// <summary>
/// US-P4-GRW-01 AC1: the company's own figures for the upgrade preview. Counts only, from what its plan already records:
/// nothing that maintenance would compute.
/// </summary>
public sealed class MaintenancePreview(IEnumerable<IUsageSource> counts, IVerifiedUsage usage, PlanDay day)
{
    public async Task<Preview> ReadAsync(CancellationToken cancellationToken)
    {
        var since = new DateOnly(day.Today.Year, day.Today.Month, 1);
        var machines = counts.Single(c => c.Metric == Metrics.Assets);
        return new Preview(
            await machines.CountAsync(cancellationToken).ConfigureAwait(false),
            await usage.TotalSinceAsync("hours", since, cancellationToken).ConfigureAwait(false),
            since);
    }
}
