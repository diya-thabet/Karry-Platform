using System.Security.Cryptography;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Documents.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Microsoft.Extensions.Options;

namespace Karry.Modules.Documents.Application;

/// <summary>A report in the archive: its envelope, the month it is of and when it was made.</summary>
public sealed record MonthlyReportListing(Guid Id, DateOnly Month, DateTimeOffset MadeAt);

/// <summary>The current company's monthly reports (RLS).</summary>
public interface IMonthlyReportStore
{
    Task<MonthlyReport?> FindAsync(DateOnly month, CancellationToken cancellationToken);

    Task<MonthlyReport?> FindByIdAsync(Guid envelopeId, CancellationToken cancellationToken);

    /// <summary>The reports made, the newest month first.</summary>
    Task<IReadOnlyList<MonthlyReportListing>> ListAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Saves the report with its envelope and the ledger entry; false, with nothing saved, when the month already has one.
    /// </summary>
    Task<bool> TryAddAsync(DocumentEnvelope envelope, MonthlyReport report, CancellationToken cancellationToken);
}

/// <summary>Draws the monthly report as a PDF (Documents.Infrastructure).</summary>
public interface IMonthlyReportRenderer
{
    byte[] Render(MonthlyReportContent content, Uri verification);
}

/// <summary>What issuing takes besides the content: the store, the renderer and where the public page is.</summary>
public sealed record ReportPress(IMonthlyReportStore Store, IMonthlyReportRenderer Renderer, IOptions<DocumentsOptions> Options);

/// <summary>
/// Issues a company's report of a month once (ADR-0053 §4): asking again answers the one already made, whatever has
/// happened since.
/// </summary>
public sealed class MonthlyReportIssuing(MonthlyReportContents contents, ReportPress press, ITenantContext tenant, TimeProvider clock)
{
    public static readonly Error NotFound = Error.NotFound("documents.not_found", "No such report.");

    public async Task<MonthlyReport> IssueAsync(DateOnly month, CancellationToken cancellationToken)
    {
        var first = new DateOnly(month.Year, month.Month, 1);
        if (await press.Store.FindAsync(first, cancellationToken).ConfigureAwait(false) is { } made)
        {
            return made;
        }

        var content = await contents.OfAsync(first, cancellationToken).ConfigureAwait(false);
        return await PrintAsync(content, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The month's report made now, or null when there is nothing to make: it exists already, or nothing was recorded.
    /// </summary>
    public async Task<MonthlyReport?> IssueIfRecordedAsync(DateOnly month, CancellationToken cancellationToken)
    {
        var first = new DateOnly(month.Year, month.Month, 1);
        if (await press.Store.FindAsync(first, cancellationToken).ConfigureAwait(false) is not null)
        {
            return null;
        }

        var content = await contents.OfAsync(first, cancellationToken).ConfigureAwait(false);
        return content.IsEmpty ? null : await PrintAsync(content, cancellationToken).ConfigureAwait(false);
    }

    private async Task<MonthlyReport> PrintAsync(MonthlyReportContent content, CancellationToken cancellationToken)
    {
        var first = content.Period.Month;
        var company = tenant.Current ?? throw new InvalidOperationException("A report belongs to a company.");
        var id = EntityId.New<DocumentEnvelopeId>(clock);
        var token = DocumentEnvelope.NewToken();
        var pdf = press.Renderer.Render(content, press.Options.Value.VerificationFor(id.Value, token));
        var envelope = DocumentEnvelope.IssueMonthlyReport(clock, company, new MonthlyReportDocument
        {
            Id = id,
            Month = first,
            ContentHash = content.Hash(),
            PdfHash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(pdf)),
            Token = token,
        });
        var report = new MonthlyReport { EnvelopeId = id.Value, TenantId = company, Month = first, Pdf = pdf, MadeAt = envelope.IssuedAt };
        if (await press.Store.TryAddAsync(envelope, report, cancellationToken).ConfigureAwait(false))
        {
            return report;
        }

        // Another run made it between the look and the save: that one is the report.
        return await press.Store.FindAsync(first, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The month's report was refused and is not there.");
    }
}
