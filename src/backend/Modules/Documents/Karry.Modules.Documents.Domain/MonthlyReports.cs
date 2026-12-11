using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Documents.Domain;

/// <summary>A company's monthly report was issued (ADR-0053 §4): its hashes are in the ledger from then on.</summary>
[EventType("documents.monthly_report_issued.v1")]
[AuditSubject("document", nameof(EnvelopeId))]
public sealed record MonthlyReportIssued : DomainEvent
{
    public required Guid EnvelopeId { get; init; }

    public required DateOnly Month { get; init; }

    public required string ContentHash { get; init; }

    public required string PdfHash { get; init; }
}

/// <summary>A monthly report as issued: its month, the hashes and the token.</summary>
public sealed record MonthlyReportDocument
{
    public required DocumentEnvelopeId Id { get; init; }

    /// <summary>The first day of the month.</summary>
    public required DateOnly Month { get; init; }

    public required string ContentHash { get; init; }

    public required string PdfHash { get; init; }

    public required string Token { get; init; }
}

/// <summary>
/// The report of one month as it was made (ADR-0053 §4), one per company and month. Its PDF is kept: the verification
/// token in its QR is never stored, so it could not be drawn again.
/// </summary>
public sealed class MonthlyReport : ITenantOwned
{
    public required Guid EnvelopeId { get; init; }

    public TenantId TenantId { get; init; }

    public required DateOnly Month { get; init; }

    public required byte[] Pdf { get; init; }

    public DateTimeOffset MadeAt { get; init; }
}
