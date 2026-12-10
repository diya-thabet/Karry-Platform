using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Integrity.Contracts;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Integrity.Application;

/// <summary>The open flags of one rule and severity.</summary>
public sealed record FlagTally(string Rule, string Severity, int Count);

/// <summary>The flags one rule opened on one day (UTC).</summary>
public sealed record FlagDay(DateOnly Day, string Rule, int Opened);

/// <summary>Counts the current company's flags (RLS).</summary>
public interface IFlagCounter
{
    Task<IReadOnlyList<FlagTally>> OpenAsync(DashboardScope scope, CancellationToken cancellationToken);

    /// <summary>Opened in the period, by day and rule, oldest day first.</summary>
    Task<IReadOnlyList<FlagDay>> OpenedAsync(DashboardScope scope, CancellationToken cancellationToken);
}

/// <summary>What the integrity dashboard shows: open flags, how they came in, and the modules' own numbers.</summary>
public sealed record Dashboard(IReadOnlyList<FlagTally> Open, IReadOnlyList<FlagDay> Trend, IReadOnlyList<DashboardCount> Counts);

/// <summary>What is asked for: one site or all the caller's, over 30 or 90 days.</summary>
public sealed record DashboardQuery
{
    public Guid? SiteId { get; init; }

    public int? Days { get; init; }
}

/// <summary>The integrity dashboard (US-P3-INT-01 AC1 and AC2, ADR-0048), for the sites whose flags the caller reads.</summary>
public sealed class DashboardOperations(IFlagCounter flags, IEnumerable<IDashboardCounts> counters, ICallerAccess caller, TimeProvider clock)
{
    public const int ShortTrend = 30;
    public const int LongTrend = 90;

    public static readonly Error DaysInvalid = Error.Validation("integrity.dashboard_days_invalid", "The dashboard looks back 30 or 90 days.");

    public async Task<Result<Dashboard>> ReportAsync(DashboardQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var days = query.Days ?? ShortTrend;
        if (days is not (ShortTrend or LongTrend))
        {
            return DaysInvalid;
        }

        var scope = ScopeOf(query.SiteId, days);
        var counts = new List<DashboardCount>();
        foreach (var counter in counters)
        {
            counts.Add(await counter.CountAsync(scope, cancellationToken).ConfigureAwait(false));
        }

        var open = await flags.OpenAsync(scope, cancellationToken).ConfigureAwait(false);
        var trend = await flags.OpenedAsync(scope, cancellationToken).ConfigureAwait(false);
        return new Dashboard(open, trend, [.. counts.OrderBy(c => c.Tile, StringComparer.Ordinal)]);
    }

    /// <summary>The asked site when the caller sees it, else nothing; without one, all they see. The period is whole UTC days.</summary>
    private DashboardScope ScopeOf(Guid? siteId, int days)
    {
        var allowed = caller.Current.ScopeOf(IntegrityPermissions.FlagsRead);
        IReadOnlySet<Guid>? sites = allowed.TenantWide ? null : allowed.Sites;
        if (siteId is { } asked)
        {
            sites = allowed.CoversSite(asked) ? new HashSet<Guid> { asked } : new HashSet<Guid>();
        }

        return DashboardPeriod.Of(clock, days) with { Sites = sites };
    }
}

/// <summary>The days a dashboard or a ranking looks back over: whole UTC days, today included.</summary>
public static class DashboardPeriod
{
    public static DashboardScope Of(TimeProvider clock, int days)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var now = clock.GetUtcNow();
        return new DashboardScope { Now = now, Since = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddDays(1 - days) };
    }
}
