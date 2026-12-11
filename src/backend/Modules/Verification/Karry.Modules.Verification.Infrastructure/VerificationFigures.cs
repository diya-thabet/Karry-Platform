using Karry.Modules.Documents.Contracts;
using Karry.Modules.Verification.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Verification.Infrastructure;

/// <summary>
/// How long entries waited for a person (US-P3-INT-02 AC1, ADR-0053 §6): from an entry reaching the queue to the first
/// approval, rejection or correction, for the entries so decided in the month, with those still waiting at its end.
/// </summary>
internal sealed class VerificationFigures(VerificationDbContext db) : IReportFigures
{
    private static readonly string[] ByAPerson = [ReviewActionKinds.Approve, ReviewActionKinds.Reject, ReviewActionKinds.Correct];

    public async Task<IReadOnlyList<ReportLine>> ReadAsync(ReportPeriod period, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(period);
        var hours = await HoursToDecideAsync(period, cancellationToken).ConfigureAwait(false);
        var waiting = await WaitingAsync(period, cancellationToken).ConfigureAwait(false);
        List<ReportLine> lines = [ReportLine.Count("verification.entries_decided", hours.Count), ReportLine.Count("verification.entries_waiting", waiting)];
        if (hours.Count > 0)
        {
            lines.Add(ReportLine.Number("verification.decision_hours_median", NearestRank(hours, 0.5m), 1));
            lines.Add(ReportLine.Number("verification.decision_hours_p90", NearestRank(hours, 0.9m), 1));
        }

        return lines;
    }

    /// <summary>The value at or below which that share of them lies, one of the values (PostgreSQL's <c>percentile_disc</c>).</summary>
    private static decimal NearestRank(IReadOnlyList<decimal> ordered, decimal share) =>
        ordered[(int)Math.Ceiling(share * ordered.Count) - 1];

    private async Task<IReadOnlyList<decimal>> HoursToDecideAsync(ReportPeriod period, CancellationToken cancellationToken)
    {
        var decided = await db.Actions.AsNoTracking()
            .Where(a => ByAPerson.Contains(a.Kind) && a.At < period.To)
            .GroupBy(a => a.ItemId)
            .Select(g => new { Item = g.Key, At = g.Min(a => a.At) })
            .Where(first => first.At >= period.From)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var ids = decided.Select(d => d.Item).ToList();
        var arrived = await db.Items.AsNoTracking().Where(i => ids.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, i => i.CreatedAt, cancellationToken)
            .ConfigureAwait(false);
        return [.. decided.Select(d => (decimal)(d.At - arrived[d.Item]).TotalHours).Order()];
    }

    private async Task<int> WaitingAsync(ReportPeriod period, CancellationToken cancellationToken)
    {
        var settling = ByAPerson.Append(ReviewActionKinds.AutoApprove).ToArray();
        return await db.Items.AsNoTracking()
            .Where(i => i.CreatedAt < period.To)
            .CountAsync(i => !db.Actions.Any(a => a.ItemId == i.Id && settling.Contains(a.Kind) && a.At < period.To), cancellationToken)
            .ConfigureAwait(false);
    }
}
