using Karry.BuildingBlocks.Persistence;
using Karry.Modules.Documents.Application;
using Karry.Modules.Documents.Domain;
using Microsoft.EntityFrameworkCore;

namespace Karry.Modules.Documents.Infrastructure;

internal sealed class MonthlyReportStore(DocumentsDbContext db, IDocumentEnvelopeStore envelopes) : IMonthlyReportStore
{
    public Task<MonthlyReport?> FindAsync(DateOnly month, CancellationToken cancellationToken) =>
        db.MonthlyReports.AsNoTracking().FirstOrDefaultAsync(r => r.Month == month, cancellationToken);

    public Task<MonthlyReport?> FindByIdAsync(Guid envelopeId, CancellationToken cancellationToken) =>
        db.MonthlyReports.AsNoTracking().FirstOrDefaultAsync(r => r.EnvelopeId == envelopeId, cancellationToken);

    public async Task<IReadOnlyList<MonthlyReportListing>> ListAsync(CancellationToken cancellationToken) =>
        await db.MonthlyReports.AsNoTracking()
            .OrderByDescending(r => r.Month)
            .Select(r => new MonthlyReportListing(r.EnvelopeId, r.Month, r.MadeAt))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<bool> TryAddAsync(DocumentEnvelope envelope, MonthlyReport report, CancellationToken cancellationToken)
    {
        envelopes.Add(envelope);
        db.MonthlyReports.Add(report);
        return db.TrySaveChangesAsync(cancellationToken);
    }
}
