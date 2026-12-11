using Karry.Modules.Documents.Contracts;
using Karry.Modules.Weighbridge.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Weighbridge.Infrastructure;

/// <summary>
/// The ticket corrections of the month (US-P3-INT-02 AC1): a signed ticket is corrected by reversing it (ADR-0051), so
/// they are the reversals that took effect in the month.
/// </summary>
internal sealed class WeighbridgeFigures(WeighbridgeDbContext db) : IReportFigures
{
    public async Task<IReadOnlyList<ReportLine>> ReadAsync(ReportPeriod period, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(period);
        var reversals = await db.Reversals.AsNoTracking()
            .Where(r => r.Status == ReversalStatus.Effective)
            .CountAsync(r => r.DecidedAt >= period.From && r.DecidedAt < period.To, cancellationToken)
            .ConfigureAwait(false);
        return [ReportLine.Count("weighbridge.ticket_reversals", reversals)];
    }
}
