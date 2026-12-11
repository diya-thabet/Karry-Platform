using Karry.Modules.Documents.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Integrity.Infrastructure;

/// <summary>What was found and what was fixed in the month (US-P3-INT-02 AC1, ADR-0053 §6).</summary>
internal sealed class IntegrityFigures(IntegrityDbContext db) : IReportFigures
{
    /// <summary>The close reason of a flag a person resolved through its case starts with this.</summary>
    private const string ByCase = "case:";

    public async Task<IReadOnlyList<ReportLine>> ReadAsync(ReportPeriod period, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(period);
        var flags = db.Flags.AsNoTracking();
        var closed = flags.Where(f => f.ClosedAt >= period.From && f.ClosedAt < period.To);
        var opened = await flags.CountAsync(f => f.OpenedAt >= period.From && f.OpenedAt < period.To, cancellationToken).ConfigureAwait(false);
        var byCase = await closed.CountAsync(f => f.CloseReason!.StartsWith(ByCase), cancellationToken).ConfigureAwait(false);
        var allClosed = await closed.CountAsync(cancellationToken).ConfigureAwait(false);
        var cases = await db.Cases.AsNoTracking()
            .CountAsync(c => c.ResolvedAt >= period.From && c.ResolvedAt < period.To, cancellationToken).ConfigureAwait(false);
        return
        [
            ReportLine.Count("integrity.flags_opened", opened),
            ReportLine.Count("integrity.flags_resolved_by_case", byCase),
            ReportLine.Count("integrity.flags_cleared", allClosed - byCase),
            ReportLine.Count("integrity.cases_resolved", cases),
        ];
    }
}
