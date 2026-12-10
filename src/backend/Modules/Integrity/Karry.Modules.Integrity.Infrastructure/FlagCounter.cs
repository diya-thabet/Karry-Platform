using Karry.Modules.Integrity.Application;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Integrity.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Integrity.Infrastructure;

internal sealed class FlagCounter(IntegrityDbContext db) : IFlagCounter, ILeaderboards
{
    /// <summary>The sites by the high and critical flags opened in the period.</summary>
    public async Task<Leaderboard> RankAsync(DashboardScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var sites = await In(scope).Where(f => f.OpenedAt >= scope.Since && f.SiteId != null)
            .GroupBy(f => f.SiteId!.Value)
            .Select(g => new { Site = g.Key, Total = g.Count(), Serious = g.Count(f => f.Severity == "high" || f.Severity == "critical") })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return Leaderboard.Of(Leaderboard.Sites, sites.Select(s => new LeaderRow(s.Site.ToString("D"), null, s.Total, s.Serious)));
    }

    public async Task<IReadOnlyList<FlagTally>> OpenAsync(DashboardScope scope, CancellationToken cancellationToken)
    {
        var tallies = await In(scope).Where(f => f.ClosedAt == null)
            .GroupBy(f => new { f.Rule, f.Severity })
            .Select(g => new { g.Key.Rule, g.Key.Severity, Count = g.Count() })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. tallies.OrderBy(t => t.Rule, StringComparer.Ordinal).Select(t => new FlagTally(t.Rule, t.Severity, t.Count))];
    }

    public async Task<IReadOnlyList<FlagDay>> OpenedAsync(DashboardScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        // Npgsql reads the parts of a timestamp with time zone in UTC.
        var days = await In(scope).Where(f => f.OpenedAt >= scope.Since)
            .GroupBy(f => new { f.OpenedAt.Year, f.OpenedAt.Month, f.OpenedAt.Day, f.Rule })
            .Select(g => new { g.Key.Year, g.Key.Month, g.Key.Day, g.Key.Rule, Opened = g.Count() })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. days.Select(d => new FlagDay(new DateOnly(d.Year, d.Month, d.Day), d.Rule, d.Opened)).OrderBy(d => d.Day).ThenBy(d => d.Rule, StringComparer.Ordinal)];
    }

    /// <summary>The flags of the scope's sites; a flag without a site belongs to the company.</summary>
    private IQueryable<IntegrityFlag> In(DashboardScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var flags = db.Flags.AsNoTracking();
        return scope.Sites is { } sites ? flags.Where(f => f.SiteId != null && sites.Contains(f.SiteId.Value)) : flags;
    }
}
