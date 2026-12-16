namespace Karry.Modules.Maintenance.Domain;

/// <summary>A period a figure is computed over, and the moment it is computed: a period still running stops at it.</summary>
public sealed record KpiPeriod(DateTimeOffset From, DateTimeOffset To, DateTimeOffset Now)
{
    public DateTimeOffset End => To < Now ? To : Now;
}

/// <summary>The sums a figure is made of; a type's or a site's figures add the sums, never average the machines' (kpi-1).</summary>
public sealed record KpiSums
{
    public decimal PeriodHours { get; init; }

    public decimal PlannedHours { get; init; }

    public decimal UnplannedHours { get; init; }

    public int Failures { get; init; }

    public int RestoredFailures { get; init; }

    public decimal RestoreHours { get; init; }

    /// <summary>The verified operating hours of the machines that have an hours meter, and their failures.</summary>
    public decimal OperatingHours { get; init; }

    public int MeteredFailures { get; init; }

    public bool Metered { get; init; }

    public static KpiSums operator +(KpiSums left, KpiSums right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        return new()
        {
            PeriodHours = left.PeriodHours + right.PeriodHours,
            PlannedHours = left.PlannedHours + right.PlannedHours,
            UnplannedHours = left.UnplannedHours + right.UnplannedHours,
            Failures = left.Failures + right.Failures,
            RestoredFailures = left.RestoredFailures + right.RestoredFailures,
            RestoreHours = left.RestoreHours + right.RestoreHours,
            OperatingHours = left.OperatingHours + right.OperatingHours,
            MeteredFailures = left.MeteredFailures + right.MeteredFailures,
            Metered = left.Metered || right.Metered,
        };
    }

    /// <summary>Availability in percent, to two decimals; null for a period with no hours.</summary>
    public decimal? Availability => PeriodHours > 0 ? Round(100m * (PeriodHours - PlannedHours - UnplannedHours) / PeriodHours) : null;

    /// <summary>Mean time to restore, in hours; null when no failure of the period is closed.</summary>
    public decimal? Mttr => RestoredFailures > 0 ? Round(RestoreHours / RestoredFailures) : null;

    /// <summary>Operating hours between failures; null (not defined) without a failure or without an hours meter.</summary>
    public decimal? Mtbf => Metered && MeteredFailures > 0 ? Round(OperatingHours / MeteredFailures) : null;

    /// <summary>Why the MTBF is not defined: <c>no_hours_meter</c> or <c>no_failure</c>; null when it is.</summary>
    public string? MtbfUnknown => Mtbf is not null ? null : Metered ? "no_failure" : "no_hours_meter";

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}

/// <summary>Availability, MTBF and MTTR from a machine's downtime events (<c>kpi-1</c>, docs/03-domain/maintenance-kpis.md).</summary>
public static class Kpis
{
    public const string Version = "kpi-1";

    /// <param name="period">The period computed.</param>
    /// <param name="events">The machine's events that overlap it, recorded and computed.</param>
    /// <param name="operatingHours">Its verified operating hours in the period; null when it has no hours meter.</param>
    public static KpiSums Of(KpiPeriod period, IReadOnlyList<DowntimeEvent> events, decimal? operatingHours)
    {
        ArgumentNullException.ThrowIfNull(period);
        ArgumentNullException.ThrowIfNull(events);
        var maintenance = events.Where(e => DowntimeCauses.IsMaintenance(e.Cause)).ToList();
        var failures = maintenance.Where(e => IsFailure(e) && e.StartedAt >= period.From && e.StartedAt < period.End).ToList();
        var restored = failures.Where(e => e.EndedAt is not null).ToList();
        var unplanned = Hours(period, maintenance.Where(e => e.Cause != DowntimeCauses.PlannedMaintenance));
        return new KpiSums
        {
            PeriodHours = Math.Max(0m, Span(period.From, period.End)),
            UnplannedHours = unplanned,
            // A minute both planned and unplanned counts once, as unplanned.
            PlannedHours = Hours(period, maintenance) - unplanned,
            Failures = failures.Count,
            RestoredFailures = restored.Count,
            RestoreHours = restored.Sum(e => Span(e.StartedAt, e.EndedAt!.Value)),
            OperatingHours = operatingHours ?? 0m,
            MeteredFailures = operatingHours is null ? 0 : failures.Count,
            Metered = operatingHours is not null,
        };
    }

    /// <summary>A breakdown, corrective work or a person's own record of one; a shift stop is never a failure.</summary>
    private static bool IsFailure(DowntimeEvent e) =>
        e.Cause != DowntimeCauses.PlannedMaintenance && e.Source != DowntimeSources.ShiftStoppage;

    private static decimal Span(DateTimeOffset from, DateTimeOffset to) => (decimal)(to - from).TotalHours;

    /// <summary>The hours the events cover inside the period, a minute covered twice counted once.</summary>
    private static decimal Hours(KpiPeriod period, IEnumerable<DowntimeEvent> events)
    {
        var total = 0m;
        var covered = period.From;
        foreach (var (start, end) in events
            .Select(e => (Start: Later(e.StartedAt, period.From), End: Earlier(e.EndedAt ?? period.End, period.End)))
            .Where(span => span.End > span.Start)
            .OrderBy(span => span.Start))
        {
            if (end > covered)
            {
                total += Span(Later(start, covered), end);
                covered = end;
            }
        }

        return total;
    }

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private static DateTimeOffset Earlier(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}
