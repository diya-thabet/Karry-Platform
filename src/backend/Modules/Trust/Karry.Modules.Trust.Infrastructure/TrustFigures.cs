using Karry.Modules.Documents.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Trust.Infrastructure;

/// <summary>
/// The records signed in the month, each once however many times it was signed (two people, or a corrected version):
/// the paper forms it replaced (US-P3-INT-02 AC1).
/// </summary>
internal sealed class TrustFigures(TrustDbContext db) : IReportFigures
{
    public async Task<IReadOnlyList<ReportLine>> ReadAsync(ReportPeriod period, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(period);
        var records = await db.SignatureEnvelopes.AsNoTracking()
            .Where(e => e.ReceivedAt >= period.From && e.ReceivedAt < period.To)
            .Select(e => new { e.RecordType, e.RecordId })
            .Distinct()
            .CountAsync(cancellationToken)
            .ConfigureAwait(false);
        return [ReportLine.Count("trust.signed_records", records)];
    }
}
