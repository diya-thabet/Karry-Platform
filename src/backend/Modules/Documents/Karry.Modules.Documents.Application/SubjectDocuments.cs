using System.Security.Cryptography;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Documents.Domain;
using Karry.SharedKernel.Identity;

namespace Karry.Modules.Documents.Application;

/// <summary>A document about one record (a ticket, a daily close or an order's day) ready to issue: its content, the record, its site and day.</summary>
public sealed record SubjectDocument
{
    public required ScaleTicketContent Content { get; init; }

    public required Guid SubjectId { get; init; }

    public required Guid SiteId { get; init; }

    public required DateOnly Day { get; init; }
}

/// <summary>
/// Issues such a document (ADR-0040 §3): a new envelope with a fresh token, the PDF with the content hash and the QR, then
/// the envelope saved with its ledger entry. Each print is a new envelope; the Workers add the server's signature later.
/// </summary>
public sealed class SubjectDocumentIssuer(DocumentOutput output, ITenantContext tenant, TimeProvider clock)
{
    public async Task<IssuedDocument> IssueAsync(SubjectDocument document, TicketPrint print, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(print);
        var company = tenant.Current ?? throw new InvalidOperationException("A document belongs to a company.");
        var id = EntityId.New<DocumentEnvelopeId>(clock);
        var token = DocumentEnvelope.NewToken();
        var content = document.Content;
        var pdf = output.Renderer.Render(content, output.Options.Value.VerificationFor(id.Value, token), print with { Document = content.Type });
        var pdfHash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(pdf));
        var issued = new TicketDocument
        {
            Id = id,
            SiteId = document.SiteId,
            TicketId = document.SubjectId,
            Reference = content.Reference,
            Day = document.Day,
            ContentHash = content.Hash(),
            PdfHash = pdfHash,
            Token = token,
            IssuedBy = output.Caller.Subject,
            Type = content.Type,
        };
        output.Store.Add(content.Type switch
        {
            DocumentEnvelope.DailyClose => DocumentEnvelope.IssueDailyClose(clock, company, issued),
            DocumentEnvelope.OrderNote => DocumentEnvelope.IssueOrderNote(clock, company, issued),
            _ => DocumentEnvelope.IssueScaleTicket(clock, company, issued),
        });
        await output.Store.SaveAsync(cancellationToken).ConfigureAwait(false);
        return new IssuedDocument(id.Value, pdf, content.Hash(), pdfHash);
    }
}
