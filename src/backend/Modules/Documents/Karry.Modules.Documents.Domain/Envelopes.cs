using System.Security.Cryptography;
using Karry.SharedKernel.Domain;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Documents.Domain;

public readonly record struct DocumentEnvelopeId(Guid Value) : IEntityId<DocumentEnvelopeId>
{
    public static DocumentEnvelopeId From(Guid value) => new(value);

    public override string ToString() => Value.ToString("D");
}

/// <summary>A shift report was issued (ADR-0040 §3): its hashes are in the ledger from then on, with who issued it.</summary>
[EventType("documents.shift_report_issued.v1")]
[AuditSubject("document", nameof(EnvelopeId), Site = nameof(SiteId))]
public sealed record ShiftReportIssued(
    Guid EnvelopeId, Guid SiteId, DateOnly ShiftDate, string ShiftCode, string ContentHash, string PdfHash, string? IssuedBy) : DomainEvent;

/// <summary>
/// A scale ticket's PDF was issued (ADR-0044, ADR-0040 §3), or its delivery note (<see cref="Document"/>, ADR-0051 §4):
/// its hashes are in the ledger from then on.
/// </summary>
[EventType("documents.scale_ticket_issued.v1")]
[AuditSubject("document", nameof(EnvelopeId), Site = nameof(SiteId))]
public sealed record ScaleTicketDocumentIssued : DomainEvent
{
    public required Guid EnvelopeId { get; init; }

    public required Guid SiteId { get; init; }

    public required Guid TicketId { get; init; }

    public required string Reference { get; init; }

    public required string ContentHash { get; init; }

    public required string PdfHash { get; init; }

    public string? IssuedBy { get; init; }

    /// <summary>Which document of the ticket: <c>scale_ticket</c> (the ticket) or <c>delivery_note</c>.</summary>
    public string Document { get; init; } = DocumentEnvelope.ScaleTicket;
}

/// <summary>A shift report as issued: its site and shift, the hashes and the token.</summary>
public sealed record ShiftReportDocument
{
    public required DocumentEnvelopeId Id { get; init; }

    public required Guid SiteId { get; init; }

    public required DateOnly ShiftDate { get; init; }

    public required string ShiftCode { get; init; }

    public required string ContentHash { get; init; }

    public required string PdfHash { get; init; }

    public required string Token { get; init; }

    public string? IssuedBy { get; init; }
}

/// <summary>
/// A scale ticket's document as issued, or a daily close's: which ticket (or close), its printed reference and day, the
/// hashes and the token.
/// </summary>
public sealed record TicketDocument
{
    public required DocumentEnvelopeId Id { get; init; }

    public required Guid SiteId { get; init; }

    /// <summary>The ticket, or the close of a <see cref="DocumentEnvelope.DailyClose"/>.</summary>
    public required Guid TicketId { get; init; }

    /// <summary>The ticket's number as printed (its provisional number after it, when it had one), or a close's day.</summary>
    public required string Reference { get; init; }

    /// <summary>The company's day of the ticket.</summary>
    public required DateOnly Day { get; init; }

    public required string ContentHash { get; init; }

    public required string PdfHash { get; init; }

    public required string Token { get; init; }

    public string? IssuedBy { get; init; }

    /// <summary>The ticket itself (<see cref="DocumentEnvelope.ScaleTicket"/>) or its delivery note (<see cref="DocumentEnvelope.DeliveryNote"/>).</summary>
    public string Type { get; init; } = DocumentEnvelope.ScaleTicket;
}

/// <summary>A daily close's PDF was issued (ADR-0051 §6): its hashes are in the ledger from then on.</summary>
[EventType("documents.daily_close_issued.v1")]
[AuditSubject("document", nameof(EnvelopeId), Site = nameof(SiteId))]
public sealed record DailyCloseDocumentIssued : DomainEvent
{
    public required Guid EnvelopeId { get; init; }

    public required Guid SiteId { get; init; }

    public required Guid CloseId { get; init; }

    public required DateOnly Day { get; init; }

    public required string ContentHash { get; init; }

    public required string PdfHash { get; init; }

    public string? IssuedBy { get; init; }
}

/// <summary>An order's delivery note of a day was issued (ADR-0051 §4): its hashes are in the ledger from then on.</summary>
[EventType("documents.order_delivery_note_issued.v1")]
[AuditSubject("document", nameof(EnvelopeId), Site = nameof(SiteId))]
public sealed record OrderNoteIssued : DomainEvent
{
    public required Guid EnvelopeId { get; init; }

    public required Guid SiteId { get; init; }

    public required Guid OrderId { get; init; }

    public required DateOnly Day { get; init; }

    public required string ContentHash { get; init; }

    public required string PdfHash { get; init; }

    public string? IssuedBy { get; init; }
}

/// <summary>The server signed an issued document's envelope (ADR-0040 §3): ledgered with the key version.</summary>
[EventType("documents.envelope_signed.v1")]
[AuditSubject("document", nameof(EnvelopeId), Site = nameof(SiteId))]
public sealed record EnvelopeSigned(Guid EnvelopeId, Guid? SiteId, string KeyId, string Signature) : DomainEvent;

/// <summary>
/// One issued document (ADR-0040 §3): what it is about, the hash of its content (printed in its footer) and of its PDF,
/// the hash of its verification token (the token itself is never stored), who issued it and when. Never changed, except
/// the server's signature, added once when the signing service answers. Issuing again makes a new envelope.
/// </summary>
public sealed class DocumentEnvelope : AggregateRoot<DocumentEnvelopeId>, ITenantOwned
{
    public const string ShiftReport = "shift_report";

    public const string ScaleTicket = "scale_ticket";

    /// <summary>A ticket's delivery note (ADR-0051 §4): the ticket for the customer, without its price.</summary>
    public const string DeliveryNote = "delivery_note";

    /// <summary>A site's daily close (ADR-0051 §6): the totals the weighmaster signed at the desk.</summary>
    public const string DailyClose = "daily_close";

    /// <summary>An order's delivery note of a day (ADR-0051 §4): its loads and their total, without a price.</summary>
    public const string OrderNote = "order_delivery_note";

    /// <summary>The company's monthly savings and integrity report (ADR-0053): of no site.</summary>
    public const string MonthlyReport = "monthly_report";

    private DocumentEnvelope(DocumentEnvelopeId id)
        : base(id)
    {
    }

    // EF Core
    private DocumentEnvelope()
        : base(default)
    {
    }

    public TenantId TenantId { get; private set; }

    public string Type { get; private set; } = null!;

    /// <summary>The site the document is of; none for the company's monthly report.</summary>
    public Guid? SiteId { get; private set; }

    /// <summary>The document's day: the shift's date, or the company's day of a ticket.</summary>
    public DateOnly ShiftDate { get; private set; }

    /// <summary>The shift's code (a shift report); null for another document.</summary>
    public string? ShiftCode { get; private set; }

    /// <summary>What the document is about, by ID (a scale ticket); null for a shift report.</summary>
    public Guid? SubjectId { get; private set; }

    /// <summary>The reference the document prints (a ticket's number); null for a shift report.</summary>
    public string? Reference { get; private set; }

    public string ContentHash { get; private set; } = null!;

    public string PdfHash { get; private set; } = null!;

    /// <summary>SHA-256 (hex) of the verification token: the token travels only in the QR's fragment.</summary>
    public string TokenHash { get; private set; } = null!;

    public string? IssuedBy { get; private set; }

    public DateTimeOffset IssuedAt { get; private set; }

    /// <summary>The server's signature over the PDF hash (ADR-0033), once the signing service answered; null until then.</summary>
    public string? Signature { get; private set; }

    public string? SignatureKeyId { get; private set; }

    public DateTimeOffset? SignedAt { get; private set; }

    /// <summary>A new verification token: 128 random bits, base64url (it goes in the QR only).</summary>
    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The hash of a token as it is stored and compared (lower-case hex).</summary>
    public static string HashOf(string token) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));

    /// <summary>
    /// What the server signs: the SHA-256 of <c>{envelopeId}|{contentHash}|{pdfHash}</c>, which binds both hashes to this
    /// envelope (a signature cannot be moved to another document).
    /// </summary>
    public byte[] SignedDigest() => SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{Id.Value:D}|{ContentHash}|{PdfHash}"));

    /// <summary>Adds the server's signature once; a signed envelope keeps its first signature (returns false).</summary>
    public bool Sign(TimeProvider clock, string keyId, string signature)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Signature is not null)
        {
            return false;
        }

        Signature = signature;
        SignatureKeyId = keyId;
        SignedAt = clock.GetUtcNow();
        Raise(new EnvelopeSigned(Id.Value, SiteId, keyId, signature) { OccurredAt = SignedAt.Value });
        return true;
    }

    public static DocumentEnvelope IssueMonthlyReport(TimeProvider clock, TenantId tenant, MonthlyReportDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var envelope = Printed(clock, tenant, new Print(document.Id, document.ContentHash, document.PdfHash, document.Token));
        envelope.Type = MonthlyReport;
        envelope.ShiftDate = document.Month;
        envelope.Reference = document.Month.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        envelope.Raise(new MonthlyReportIssued
        {
            EnvelopeId = document.Id.Value,
            Month = document.Month,
            ContentHash = document.ContentHash,
            PdfHash = document.PdfHash,
            OccurredAt = envelope.IssuedAt,
        });
        return envelope;
    }

    public static DocumentEnvelope IssueShiftReport(TimeProvider clock, TenantId tenant, ShiftReportDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var envelope = Printed(clock, tenant, new Print(document.Id, document.ContentHash, document.PdfHash, document.Token));
        envelope.Type = ShiftReport;
        envelope.SiteId = document.SiteId;
        envelope.ShiftDate = document.ShiftDate;
        envelope.ShiftCode = document.ShiftCode;
        envelope.IssuedBy = document.IssuedBy;
        envelope.Raise(new ShiftReportIssued(
            document.Id.Value, document.SiteId, document.ShiftDate, document.ShiftCode, document.ContentHash, document.PdfHash, document.IssuedBy)
        {
            OccurredAt = envelope.IssuedAt,
        });
        return envelope;
    }

    /// <summary>What every printed document has: its ID, its hashes and the token of its QR.</summary>
    private sealed record Print(DocumentEnvelopeId Id, string ContentHash, string PdfHash, string Token);

    private static DocumentEnvelope Printed(TimeProvider clock, TenantId tenant, Print print)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentException.ThrowIfNullOrWhiteSpace(print.Token);
        return new DocumentEnvelope(print.Id)
        {
            TenantId = tenant,
            ContentHash = print.ContentHash,
            PdfHash = print.PdfHash,
            TokenHash = HashOf(print.Token),
            IssuedAt = clock.GetUtcNow(),
        };
    }

    /// <summary>
    /// The document of one record: a scale ticket's PDF (ADR-0044) or delivery note (ADR-0051 §4), a daily close (ADR-0051
    /// §6) or an order's delivery note of a day (ADR-0051 §4). A new envelope for each issue, ledgered with both hashes and
    /// the record, by the event of the document's type.
    /// </summary>
    public static DocumentEnvelope IssueAbout(TimeProvider clock, TenantId tenant, TicketDocument document)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(document.Token);
        var envelope = OfSubject(clock, tenant, document);
        envelope.Raise(Ledgered(document, envelope.IssuedAt));
        return envelope;
    }

    /// <summary>What the ledger keeps of an issue; a type that is not about one record is refused.</summary>
    private static DomainEvent Ledgered(TicketDocument document, DateTimeOffset at) => document.Type switch
    {
        ScaleTicket or DeliveryNote => new ScaleTicketDocumentIssued
        {
            EnvelopeId = document.Id.Value,
            SiteId = document.SiteId,
            TicketId = document.TicketId,
            Reference = document.Reference,
            ContentHash = document.ContentHash,
            PdfHash = document.PdfHash,
            IssuedBy = document.IssuedBy,
            Document = document.Type,
            OccurredAt = at,
        },
        DailyClose => new DailyCloseDocumentIssued
        {
            EnvelopeId = document.Id.Value,
            SiteId = document.SiteId,
            CloseId = document.TicketId,
            Day = document.Day,
            ContentHash = document.ContentHash,
            PdfHash = document.PdfHash,
            IssuedBy = document.IssuedBy,
            OccurredAt = at,
        },
        OrderNote => new OrderNoteIssued
        {
            EnvelopeId = document.Id.Value,
            SiteId = document.SiteId,
            OrderId = document.TicketId,
            Day = document.Day,
            ContentHash = document.ContentHash,
            PdfHash = document.PdfHash,
            IssuedBy = document.IssuedBy,
            OccurredAt = at,
        },
        _ => throw new ArgumentException($"No document about one record is of type '{document.Type}'.", nameof(document)),
    };

    /// <summary>The envelope of a document about one record (a ticket or a close), issued now.</summary>
    private static DocumentEnvelope OfSubject(TimeProvider clock, TenantId tenant, TicketDocument document) => new(document.Id)
    {
        TenantId = tenant,
        Type = document.Type,
        SiteId = document.SiteId,
        ShiftDate = document.Day,
        SubjectId = document.TicketId,
        Reference = document.Reference,
        ContentHash = document.ContentHash,
        PdfHash = document.PdfHash,
        TokenHash = HashOf(document.Token),
        IssuedBy = document.IssuedBy,
        IssuedAt = clock.GetUtcNow(),
    };
}

/// <summary>
/// An envelope's company and token hash, kept outside the company's rows (ADR-0040 §4): the public page knows only the
/// envelope ID and the token, so this is read before any company is known. Written with the envelope, never changed.
/// </summary>
public sealed class VerificationKey
{
    public VerificationKey(Guid envelopeId, Guid tenantId, string tokenHash)
    {
        EnvelopeId = envelopeId;
        TenantId = tenantId;
        TokenHash = tokenHash;
    }

    public Guid EnvelopeId { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>SHA-256 (hex) of the token, as in the envelope.</summary>
    public string TokenHash { get; private set; }

    public static VerificationKey Of(DocumentEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new VerificationKey(envelope.Id.Value, envelope.TenantId.Value, envelope.TokenHash);
    }
}
