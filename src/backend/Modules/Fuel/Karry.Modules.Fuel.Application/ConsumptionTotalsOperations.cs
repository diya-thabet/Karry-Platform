using Karry.Modules.Assets.Contracts;
using Karry.Modules.Fuel.Domain;
using Karry.Modules.Organization.Contracts;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Fuel.Application;

/// <summary>Which totals are asked for: site days, the length of a total and what it is of.</summary>
public sealed record TotalsQuery
{
    public DateOnly? From { get; init; }

    public DateOnly? To { get; init; }

    /// <summary><c>day</c> (default), <c>week</c> or <c>month</c>.</summary>
    public string? By { get; init; }

    /// <summary><c>asset</c> (default), <c>type</c> or <c>site</c>.</summary>
    public string? Group { get; init; }

    public Guid? SiteId { get; init; }
}

/// <summary>A total with what to call its machine, type or site.</summary>
public sealed record ConsumptionTotalLine(ConsumptionTotal Total, string Label);

public sealed record ConsumptionTotalsReport(IReadOnlyList<ConsumptionTotalLine> Items);

/// <summary>Where a refuel was filled and what its meter counts: what the totals need beside the refuels themselves.</summary>
public sealed class FuelRegistry(IStorageStore storages, ISiteDirectory sites, IMeterDirectory meters)
{
    /// <summary>The storages the caller sees (of one site, or all), each with its site.</summary>
    public async Task<IReadOnlyDictionary<Guid, SiteSummary>> StorageSitesAsync(StorageFilter filter, CancellationToken cancellationToken)
    {
        var named = (await sites.ListAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(s => s.Id);
        var found = await storages.ListAsync(filter, cancellationToken).ConfigureAwait(false);
        return found.Where(s => named.ContainsKey(s.SiteId)).ToDictionary(s => s.Id.Value, s => named[s.SiteId]);
    }

    /// <summary>Whether the company has a site of this ID.</summary>
    public async Task<bool> HasSiteAsync(Guid siteId, CancellationToken cancellationToken) =>
        (await sites.ListAsync(cancellationToken).ConfigureAwait(false)).Any(s => s.Id == siteId);

    /// <summary>A site's storages, archived ones included.</summary>
    public Task<IReadOnlyList<FuelStorage>> StoragesOfAsync(Guid siteId, CancellationToken cancellationToken) =>
        storages.ListAsync(new StorageFilter { SiteId = siteId, IncludeArchived = true }, cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, string>> MeterKindsAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var kinds = new Dictionary<Guid, string>();
        foreach (var id in ids.Distinct())
        {
            if (await meters.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } meter)
            {
                kinds[id] = meter.Kind;
            }
        }

        return kinds;
    }
}

/// <summary>Fuel put into machines per day, week or month, by machine, type or site, for the sites the caller sees.</summary>
public sealed class ConsumptionTotalsOperations(ConsumptionReading reading, FuelRegistry registry, FuelCaller caller)
{
    /// <summary>The longest span one read covers, in days.</summary>
    public const int MaxDays = 366;

    public static readonly Error PeriodInvalid = Error.Validation("fuel.totals_period_invalid", $"Choose a period of 1 to {MaxDays} days, from the earlier day to the later.");

    public static readonly Error GroupInvalid = Error.Validation("fuel.totals_group_invalid", "Total by day, week or month, of an asset, type or site.");

    public async Task<Result<ConsumptionTotalsReport>> ReportAsync(TotalsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var asked = Asked(query);
        if (!asked.IsSuccess)
        {
            return asked.Error;
        }

        var (by, group, from, to) = asked.Value;
        var scope = caller.ScopeOf(FuelPermissions.StoragesRead);
        var filter = new StorageFilter { SiteId = query.SiteId, IncludeArchived = true, VisibleSites = scope.TenantWide ? null : scope.Sites };
        var places = await registry.StorageSitesAsync(filter, cancellationToken).ConfigureAwait(false);
        // A day of slack either side of the asked days: a site's clock is not UTC.
        var since = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(-1);
        var assessment = await reading.SinceAsync(since - ConsumptionReading.History, cancellationToken).ConfigureAwait(false);
        var uses = await UsesAsync(assessment, places, cancellationToken).ConfigureAwait(false);
        var totals = ConsumptionTotals.Of(uses.Where(u => u.Day >= from && u.Day <= to), by, group);
        return new ConsumptionTotalsReport([.. totals.Select(t => new ConsumptionTotalLine(t, Label(t.Key, group, assessment, places)))]);
    }

    /// <summary>The query read: what to total by, and the days, both given and in order.</summary>
    private static Result<(TotalPeriod By, TotalGroup Group, DateOnly From, DateOnly To)> Asked(TotalsQuery query)
    {
        if (Named<TotalPeriod>(query.By ?? "day") is not { } by || Named<TotalGroup>(query.Group ?? "asset") is not { } group)
        {
            return GroupInvalid;
        }

        var days = query is { From: { } from, To: { } to } ? to.DayNumber - from.DayNumber + 1 : 0;
        return days is >= 1 and <= MaxDays ? (by, group, query.From!.Value, query.To!.Value) : PeriodInvalid;
    }

    /// <summary>The value of that name; a number or an unknown word is none.</summary>
    private static T? Named<T>(string name)
        where T : struct, Enum =>
        Enum.GetValues<T>().Cast<T?>().FirstOrDefault(v => string.Equals(v.ToString(), name, StringComparison.OrdinalIgnoreCase));

    private async Task<IReadOnlyList<FuelUse>> UsesAsync(ConsumptionAssessment assessment, IReadOnlyDictionary<Guid, SiteSummary> places, CancellationToken cancellationToken)
    {
        var usage = assessment.Intervals.ToDictionary(i => i.Interval.Current.Id, i => i.Interval.Usage);
        var counted = assessment.Refuels.Where(r => places.ContainsKey(r.StorageId) && assessment.Machines.ContainsKey(r.AssetId)).ToList();
        var kinds = await registry.MeterKindsAsync(counted.Select(r => r.MeterId).OfType<Guid>(), cancellationToken).ConfigureAwait(false);
        return [.. counted.Select(r => new FuelUse
        {
            Day = SiteDay.Of(r.At, places[r.StorageId].TimeZone),
            AssetId = r.AssetId,
            AssetType = assessment.Machines[r.AssetId].Type,
            SiteId = places[r.StorageId].Id,
            Litres = r.Litres,
            Usage = usage.GetValueOrDefault(r.Id) is { } worked && worked > 0 ? worked : null,
            MeterKind = r.MeterId is { } meter ? kinds.GetValueOrDefault(meter) : null,
        })];
    }

    private static string Label(string key, TotalGroup group, ConsumptionAssessment assessment, IReadOnlyDictionary<Guid, SiteSummary> places) => group switch
    {
        TotalGroup.Asset => assessment.Machines[Guid.Parse(key)].Code,
        TotalGroup.Site => places.Values.First(s => s.Id == Guid.Parse(key)).Name,
        _ => key,
    };
}
