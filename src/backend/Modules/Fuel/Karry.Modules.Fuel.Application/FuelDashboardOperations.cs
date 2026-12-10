using Karry.Modules.Fuel.Domain;
using Karry.Modules.Organization.Contracts;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Fuel.Application;

/// <summary>Which dashboard is asked for: one site and a span of its days.</summary>
public sealed record FuelDashboardQuery
{
    public Guid? SiteId { get; init; }

    public DateOnly? From { get; init; }

    public DateOnly? To { get; init; }
}

/// <summary>What one storage's records could not account for in one month (RULE-FUEL-04, ADR-0046).</summary>
public sealed record TankMonth
{
    public required Guid StorageId { get; init; }

    public required string StorageCode { get; init; }

    public required DateOnly Month { get; init; }

    /// <summary>As the reconciliation answers: <c>reconciled</c>, <c>no_opening</c> or <c>no_closing</c>.</summary>
    public required string Status { get; init; }

    public decimal? Variance { get; init; }

    public decimal? VariancePercent { get; init; }

    public decimal? ToleranceLitres { get; init; }

    public bool Exceeds { get; init; }
}

/// <summary>The fuel dashboard of one site: its consumption figures and its storages' monthly variances.</summary>
public sealed record FuelDashboard
{
    public required FuelBoard Consumption { get; init; }

    public required IReadOnlyList<TankMonth> Tanks { get; init; }
}

/// <summary>
/// Reads one site's fuel dashboard (US-P3-FUEL-08), for someone who may read its storages. The refuels are read and judged
/// once, over the whole company, then cut to the site: a machine's usual rate does not depend on the site asked for.
/// </summary>
public sealed class FuelDashboardOperations(ConsumptionReading reading, FuelRegistry registry, ReconciliationOperations reconciliations, FuelCaller caller)
{
    public static readonly Error SiteUnknown = Error.NotFound("fuel.site_not_found", "Unknown site.");

    public async Task<Result<FuelDashboard>> ReportAsync(FuelDashboardQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var days = query is { From: { } from, To: { } to } ? to.DayNumber - from.DayNumber + 1 : 0;
        if (days is < 1 or > ConsumptionTotalsOperations.MaxDays)
        {
            return ConsumptionTotalsOperations.PeriodInvalid;
        }

        if (await SeenAsync(query.SiteId, cancellationToken).ConfigureAwait(false) is not { } siteId)
        {
            return SiteUnknown;
        }

        var places = await registry.StorageSitesAsync(new StorageFilter { SiteId = siteId, IncludeArchived = true }, cancellationToken).ConfigureAwait(false);
        var period = new Period(query.From!.Value, query.To!.Value);
        return new FuelDashboard
        {
            Consumption = FuelBoard.Of(await RefuelsAsync(places, period, cancellationToken).ConfigureAwait(false)),
            Tanks = await TanksAsync(siteId, period, cancellationToken).ConfigureAwait(false),
        };
    }

    /// <summary>The asked site, when the company has it and the caller may read its storages.</summary>
    private async Task<Guid?> SeenAsync(Guid? asked, CancellationToken cancellationToken)
    {
        if (asked is not { } siteId || !caller.ScopeOf(FuelPermissions.StoragesRead).CoversSite(siteId))
        {
            return null;
        }

        return await registry.HasSiteAsync(siteId, cancellationToken).ConfigureAwait(false) ? siteId : null;
    }

    private sealed record Period(DateOnly From, DateOnly To);

    private async Task<IReadOnlyCollection<BoardRefuel>> RefuelsAsync(IReadOnlyDictionary<Guid, SiteSummary> places, Period period, CancellationToken cancellationToken)
    {
        // A day of slack before the first day: a site's clock is not UTC.
        var since = new DateTimeOffset(period.From.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(-1);
        var assessment = await reading.SinceAsync(since - ConsumptionReading.History, cancellationToken).ConfigureAwait(false);
        var judged = assessment.Intervals.ToDictionary(i => i.Interval.Current.Id);
        var filledFrom = assessment.Refuels.ToDictionary(r => r.Id, r => r.StorageId);
        var found = assessment.Refuels
            .Where(r => places.ContainsKey(r.StorageId) && assessment.Machines.ContainsKey(r.AssetId))
            .Select(r => (Stored: r, Day: SiteDay.Of(r.At, places[r.StorageId].TimeZone)))
            .Where(r => r.Day >= period.From && r.Day <= period.To)
            .ToList();
        var kinds = await registry.MeterKindsAsync(found.Select(r => r.Stored.MeterId).OfType<Guid>(), cancellationToken).ConfigureAwait(false);
        return [.. found.Select(r =>
        {
            var machine = assessment.Machines[r.Stored.AssetId];
            var interval = judged.GetValueOrDefault(r.Stored.Id);
            return new BoardRefuel
            {
                Day = r.Day,
                Refuel = new Refuel
                {
                    Id = r.Stored.Id, AssetId = r.Stored.AssetId, AssetType = machine.Type, At = r.Stored.At, Litres = r.Stored.Litres,
                    MeterId = r.Stored.MeterId, MeterReading = r.Stored.MeterReading,
                },
                StorageId = r.Stored.StorageId,
                AssetCode = machine.Code,
                MeterKind = r.Stored.MeterId is { } meter ? kinds.GetValueOrDefault(meter) : null,
                Judged = interval,
                PreviousStorageId = interval is null ? null : filledFrom[interval.Interval.Previous.Id],
            };
        })];
    }

    private async Task<IReadOnlyList<TankMonth>> TanksAsync(Guid siteId, Period period, CancellationToken cancellationToken)
    {
        var tanks = await registry.StoragesOfAsync(siteId, cancellationToken).ConfigureAwait(false);
        var months = new List<TankMonth>();
        foreach (var tank in tanks.OrderBy(t => t.Code, StringComparer.Ordinal))
        {
            for (var month = new DateOnly(period.From.Year, period.From.Month, 1); month <= period.To; month = month.AddMonths(1))
            {
                var within = new Period(Later(month, period.From), Earlier(month.AddMonths(1).AddDays(-1), period.To));
                months.Add(await TankMonthAsync(tank, month, within, cancellationToken).ConfigureAwait(false));
            }
        }

        return months;
    }

    private async Task<TankMonth> TankMonthAsync(FuelStorage tank, DateOnly month, Period within, CancellationToken cancellationToken)
    {
        var report = (await reconciliations.ForStorageAsync(tank, within.From, within.To, cancellationToken).ConfigureAwait(false)).Value;
        return new TankMonth
        {
            StorageId = tank.Id.Value,
            StorageCode = tank.Code,
            Month = month,
            Status = report.Status,
            Variance = report.Result?.Variance,
            VariancePercent = report.Result?.VariancePercent,
            ToleranceLitres = report.Result?.ToleranceLitres,
            Exceeds = report.Result?.Exceeds == true,
        };
    }

    private static DateOnly Later(DateOnly a, DateOnly b) => a > b ? a : b;

    private static DateOnly Earlier(DateOnly a, DateOnly b) => a < b ? a : b;
}
