using Karry.Modules.Fuel.Domain;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Organization.Contracts;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Fuel.Application;

/// <summary>A moment the stock was measured: a dip read in litres, or the opening stock someone declared (ADR-0046 §2).</summary>
public sealed record StockPoint
{
    public required DateTimeOffset At { get; init; }

    public required decimal DipCm { get; init; }

    public required decimal Litres { get; init; }

    /// <summary><c>dip</c> or <c>opening-stock</c>.</summary>
    public required string Source { get; init; }
}

/// <summary>What came in and what went out of a storage between two moments, in litres.</summary>
public sealed record MovementTotals(decimal Delivered, decimal Refuelled, decimal OtherUses);

/// <summary>Reads what the reconciliation adds up: the latest dip read in litres, and the litres moved between two moments.</summary>
public interface IStockMovements
{
    /// <summary>The latest dip with litres taken before the instant, or none.</summary>
    Task<StockPoint?> LatestDipBeforeAsync(StorageId storage, DateTimeOffset before, CancellationToken cancellationToken);

    /// <summary>When the first dip with litres at or after the instant was taken, or none.</summary>
    Task<DateTimeOffset?> FirstDipFromAsync(StorageId storage, DateTimeOffset from, CancellationToken cancellationToken);

    /// <summary>Deliveries, refuels and other uses (whatever their decision: the fuel left the tank) after <paramref name="after"/> up to and with <paramref name="until"/>.</summary>
    Task<MovementTotals> TotalsAsync(StorageId storage, DateTimeOffset after, DateTimeOffset until, CancellationToken cancellationToken);
}

/// <summary>Finds the measures a reconciliation starts and ends from, and what a dip step is worth there (ADR-0046 §3).</summary>
public sealed class StockReadings(IStockMovements movements, IOpeningStockStore openings, ICalibrationStore tables, ISiteDirectory sites)
{
    /// <summary>The site's time zone, or none (UTC).</summary>
    public async Task<string?> ZoneOfAsync(FuelStorage storage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(storage);
        return (await sites.ListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(s => s.Id == storage.SiteId)?.TimeZone;
    }

    /// <summary>The latest measure strictly before the instant: a dip, or an opening stock (counted from the start of its day).</summary>
    public async Task<StockPoint?> LatestBeforeAsync(StorageId id, string? zone, DateTimeOffset before, CancellationToken cancellationToken)
    {
        var dip = await movements.LatestDipBeforeAsync(id, before, cancellationToken).ConfigureAwait(false);
        var declared = (await openings.ListAsync(id, cancellationToken).ConfigureAwait(false))
            .Select(o => new StockPoint { At = SiteDay.StartOf(o.On, zone), DipCm = o.DipCm, Litres = o.Litres, Source = "opening-stock" })
            .Where(p => p.At < before)
            .OrderByDescending(p => p.At)
            .FirstOrDefault();
        return dip is not null && (declared is null || dip.At >= declared.At) ? dip : declared;
    }

    /// <summary>
    /// The first site day after <paramref name="day"/> that has a dip with litres, or none. It opens from the last measure
    /// before it, so a record of <paramref name="day"/> can change its figures however many days lie between.
    /// </summary>
    public async Task<DateOnly?> NextDippedDayAsync(StorageId id, string? zone, DateOnly day, CancellationToken cancellationToken) =>
        await movements.FirstDipFromAsync(id, SiteDay.StartOf(day.AddDays(1), zone), cancellationToken).ConfigureAwait(false) is { } at
            ? SiteDay.Of(at, zone)
            : null;

    /// <summary>
    /// What one dip step is worth in litres at the point, with the table in force that day (none: the dip was not read from a
    /// table, so zero). Read from the store, not through the caller's permissions: an upload judges what a tablet signed.
    /// </summary>
    public async Task<decimal> StepAsync(StorageId id, string? zone, StockPoint point, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(point);
        var versions = await tables.ListAsync(id, cancellationToken).ConfigureAwait(false);
        return CalibrationVersion.InForce(versions, SiteDay.Of(point.At, zone)) is { } version
            && CalibrationTable.From(version.Points) is { IsSuccess: true } table
            && table.Value.StepLitresAt(point.DipCm) is { IsSuccess: true } step
                ? step.Value
                : 0m;
    }
}

/// <summary>A storage's reconciliation for a period of site days (US-P3-FUEL-04 AC2).</summary>
public sealed record ReconciliationReport
{
    public required Guid StorageId { get; init; }

    public required DateOnly From { get; init; }

    public required DateOnly To { get; init; }

    /// <summary><c>reconciled</c>, <c>no_opening</c> (nothing measured before the period) or <c>no_closing</c> (nothing measured after the opening measure).</summary>
    public required string Status { get; init; }

    public StockPoint? Opening { get; init; }

    public StockPoint? Closing { get; init; }

    public MovementTotals? Movements { get; init; }

    public decimal DipUncertainty { get; init; }

    public decimal TolerancePercent { get; init; }

    /// <summary>False when the company switched RULE-FUEL-04 off: the figures show, no flag is raised.</summary>
    public bool RuleEnabled { get; init; }

    public ReconciliationResult? Result { get; init; }
}

/// <summary>
/// Reconciles a storage between its last measure before a period and its last measure in it: opening + delivered −
/// dispensed − closing (ADR-0046 §3). Derived on every read from the records, so late data needs no recompute.
/// </summary>
public sealed class ReconciliationOperations(StorageOperations storages, StockReadings readings, IStockMovements movements, IIntegrityFlags integrity)
{
    /// <summary>The longest period one read covers, in days.</summary>
    public const int MaxDays = 31;

    public static readonly Error PeriodInvalid = Error.Validation("fuel.period_invalid", $"Choose a period of 1 to {MaxDays} days, from the earlier day to the later.");

    /// <summary>The storage is looked for first (one of another company is not found), then the period is checked; no end day means the start day.</summary>
    public async Task<Result<ReconciliationReport>> ReportAsync(StorageId id, DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        var storage = await storages.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (!storage.IsSuccess)
        {
            return storage.Error;
        }

        if (from is not { } start)
        {
            return PeriodInvalid;
        }

        var end = to ?? start;
        if (end < start || end.DayNumber - start.DayNumber >= MaxDays)
        {
            return PeriodInvalid;
        }

        return await ForStorageAsync(storage.Value, start, end, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The reconciliation of a storage already found (no caller needed: the upload judges what a tablet signed).</summary>
    public async Task<Result<ReconciliationReport>> ForStorageAsync(FuelStorage storage, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var id = storage.Id;
        var zone = await readings.ZoneOfAsync(storage, cancellationToken).ConfigureAwait(false);
        var opening = await readings.LatestBeforeAsync(id, zone, SiteDay.StartOf(from, zone), cancellationToken).ConfigureAwait(false);
        var closing = await readings.LatestBeforeAsync(id, zone, SiteDay.StartOf(to.AddDays(1), zone), cancellationToken).ConfigureAwait(false);
        var report = new ReconciliationReport { StorageId = id.Value, From = from, To = to, Status = "reconciled", Opening = opening, Closing = closing };
        if (opening is null)
        {
            return report with { Status = "no_opening" };
        }

        if (closing is null || closing.At <= opening.At)
        {
            return report with { Status = "no_closing" };
        }

        return await JudgeAsync(report, new Span(zone, opening, closing), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The two measures a period is reconciled between, and the site's time zone.</summary>
    private sealed record Span(string? Zone, StockPoint Opening, StockPoint Closing);

    private async Task<ReconciliationReport> JudgeAsync(ReconciliationReport report, Span span, CancellationToken cancellationToken)
    {
        var (zone, opening, closing) = (span.Zone, span.Opening, span.Closing);
        var id = new StorageId(report.StorageId);
        var totals = await movements.TotalsAsync(id, opening.At, closing.At, cancellationToken).ConfigureAwait(false);
        var settings = await integrity.SettingsAsync(IntegrityRules.TankVariance, cancellationToken).ConfigureAwait(false);
        var tolerance = settings.Thresholds["varianceTolerancePercent"];
        var uncertainty = await readings.StepAsync(id, zone, opening, cancellationToken).ConfigureAwait(false)
            + await readings.StepAsync(id, zone, closing, cancellationToken).ConfigureAwait(false);
        var figures = new ReconciliationFigures
        {
            Opening = opening.Litres,
            Delivered = totals.Delivered,
            Dispensed = totals.Refuelled + totals.OtherUses,
            Closing = closing.Litres,
            DipUncertainty = uncertainty,
            TolerancePercent = tolerance,
        };
        return report with
        {
            Movements = totals,
            DipUncertainty = uncertainty,
            TolerancePercent = tolerance,
            RuleEnabled = settings.Enabled,
            Result = Reconciliation.Of(figures),
        };
    }
}
