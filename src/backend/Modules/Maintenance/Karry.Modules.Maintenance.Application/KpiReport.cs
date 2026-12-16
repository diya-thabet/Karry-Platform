using Karry.Modules.Assets.Contracts;
using Karry.Modules.FieldOps.Contracts;
using Karry.Modules.Maintenance.Domain;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Maintenance.Application;

/// <summary>What is asked: the machines of one type, on one site or on all the caller sees, over a period.</summary>
public sealed record KpiQuery(string AssetType, Guid? SiteId, DateTimeOffset? From, DateTimeOffset? To);

/// <summary>A machine's sums, with its code.</summary>
public sealed record MachineKpis(Guid AssetId, string AssetCode, Guid? SiteId, KpiSums Sums);

/// <summary>Every machine's sums and their total.</summary>
public sealed record FleetKpis(DateTimeOffset From, DateTimeOffset To, IReadOnlyList<MachineKpis> Machines, KpiSums Total);

/// <summary>What one machine was down, and ran, in a period: everything <see cref="Kpis"/> needs.</summary>
public sealed class MachineFacts(IDowntimeStore store, ShiftStoppages stoppages, IVerifiedUsage usage, IMeterDirectory meters)
{
    public async Task<KpiSums> SumsAsync(MachineAt machine, KpiPeriod period, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(machine);
        ArgumentNullException.ThrowIfNull(period);
        var recorded = await store.OfAssetAsync(machine.AssetId, period.From, period.To, cancellationToken).ConfigureAwait(false);
        var placed = await stoppages.OfAsync(machine, recorded, (period.From, period.To), cancellationToken).ConfigureAwait(false);
        return Kpis.Of(period, [.. recorded, .. placed], await HoursAsync(machine.AssetId, period, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>The verified hours of the period's days; null when no hours meter counts on the machine.</summary>
    private async Task<decimal?> HoursAsync(Guid assetId, KpiPeriod period, CancellationToken cancellationToken)
    {
        var counting = (await meters.OfAssetAsync(assetId, cancellationToken).ConfigureAwait(false)).Any(m => m.Kind == "hours" && m.Status != "replaced");
        if (!counting)
        {
            return null;
        }

        var from = DateOnly.FromDateTime(period.From.UtcDateTime);
        var to = DateOnly.FromDateTime(period.End.UtcDateTime);
        return (await usage.OfAssetAsync(assetId, "hours", cancellationToken).ConfigureAwait(false))
            .Where(day => day.Day >= from && day.Day < to)
            .Sum(day => day.Amount);
    }
}

/// <summary>US-P4-MNT-11 AC2, US-P4-ANA-02: availability, MTBF and MTTR per machine and for the type.</summary>
public sealed class KpiReport(IAssetDirectory assets, MachineRegistry registry, MachineFacts facts, ShiftStoppages stoppages)
{
    private const int DefaultDays = 30;

    public static readonly Error QueryInvalid = Error.Validation(
        "maintenance.kpi_query_invalid", "Name a machine type and a period that starts before it ends and is at most a year.");

    public async Task<Result<FleetKpis>> OfTypeAsync(KpiQuery query, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (PeriodOf(query, now) is not { } period || string.IsNullOrWhiteSpace(query.AssetType))
        {
            return QueryInvalid;
        }

        var found = new List<MachineKpis>();
        foreach (var machine in await MachinesAsync(query, cancellationToken).ConfigureAwait(false))
        {
            var site = registry.SiteOf(machine);
            var sums = await facts.SumsAsync(new MachineAt(stoppages.Company, machine.AssetId, site ?? Guid.Empty), period, cancellationToken).ConfigureAwait(false);
            found.Add(new MachineKpis(machine.AssetId, machine.Code, site, sums));
        }

        return new FleetKpis(period.From, period.To, [.. found.OrderBy(m => m.AssetCode, StringComparer.Ordinal)], found.Aggregate(new KpiSums(), (total, m) => total + m.Sums));
    }

    /// <summary>The period asked, 30 days to now by default; null when it does not start before it ends or is more than a year.</summary>
    private static KpiPeriod? PeriodOf(KpiQuery query, DateTimeOffset now)
    {
        var to = query.To ?? now;
        var from = query.From ?? to.AddDays(-DefaultDays);
        return from < to && to - from <= TimeSpan.FromDays(366) ? new KpiPeriod(from, to, now) : null;
    }

    /// <summary>The machines of the type in service, on a site the caller sees (and the one asked, if any).</summary>
    private async Task<IReadOnlyList<AssetSummary>> MachinesAsync(KpiQuery query, CancellationToken cancellationToken)
    {
        var ofType = await assets.OfTypeAsync(query.AssetType.Trim(), cancellationToken).ConfigureAwait(false);
        return [.. ofType.Where(m => !m.Disposed && registry.Sees(m)).Where(m => query.SiteId is null || registry.SiteOf(m) == query.SiteId)];
    }
}
