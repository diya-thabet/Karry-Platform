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
public sealed record EnvelopeSigned(Guid EnvelopeId, Guid SiteId, string KeyId, string Signature) : DomainEvent;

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

    public Guid SiteId { get; private set; }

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

    public static DocumentEnvelope IssueShiftReport(
        TimeProvider clock, DocumentEnvelopeId id, TenantId tenant, Guid siteId, DateOnly shiftDate, string shiftCode, string contentHash, string pdfHash,
        string token, string? issuedBy)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        var envelope = new DocumentEnvelope(id)
        {
            TenantId = tenant,
            Type = ShiftReport,
            SiteId = siteId,
            ShiftDate = shiftDate,
            ShiftCode = shiftCode,
            ContentHash = contentHash,
            PdfHash = pdfHash,
            TokenHash = HashOf(token),
            IssuedBy = issuedBy,
            IssuedAt = clock.GetUtcNow(),
        };
        envelope.Raise(new ShiftReportIssued(id.Value, siteId, shiftDate, shiftCode, contentHash, pdfHash, issuedBy) { OccurredAt = envelope.IssuedAt });
        return envelope;
    }

    /// <summary>
    /// A scale ticket's PDF (ADR-0044) or its delivery note (ADR-0051 §4): a new envelope for each issue, ledgered with
    /// both hashes and the ticket.
    /// </summary>
    public static DocumentEnvelope IssueScaleTicket(TimeProvider clock, TenantId tenant, TicketDocument document)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(document.Token);
        if (document.Type is not (ScaleTicket or DeliveryNote))
        {
            throw new ArgumentException($"A ticket's document is a {ScaleTicket} or a {DeliveryNote}.", nameof(document));
        }

        var envelope = OfSubject(clock, tenant, document);
        envelope.Raise(new ScaleTicketDocumentIssued
        {
            EnvelopeId = document.Id.Value,
            SiteId = document.SiteId,
            TicketId = document.TicketId,
            Reference = document.Reference,
            ContentHash = document.ContentHash,
            PdfHash = document.PdfHash,
            IssuedBy = document.IssuedBy,
            Document = document.Type,
            OccurredAt = envelope.IssuedAt,
        });
        return envelope;
    }

    /// <summary>A daily close's PDF (ADR-0051 §6): a new envelope for each issue, ledgered with both hashes and the close.</summary>
    public static DocumentEnvelope IssueDailyClose(TimeProvider clock, TenantId tenant, TicketDocument document)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(document.Token);
        if (document.Type != DailyClose)
        {
            throw new ArgumentException($"A close's document is a {DailyClose}.", nameof(document));
        }

        var envelope = OfSubject(clock, tenant, document);
        envelope.Raise(new DailyCloseDocumentIssued
        {
            EnvelopeId = document.Id.Value,
            SiteId = document.SiteId,
            CloseId = document.TicketId,
            Day = document.Day,
            ContentHash = document.ContentHash,
            PdfHash = document.PdfHash,
            IssuedBy = document.IssuedBy,
            OccurredAt = envelope.IssuedAt,
        });
        return envelope;
    }

    /// <summary>An order's delivery note of a day (ADR-0051 §4): a new envelope for each issue, ledgered with both hashes and the order.</summary>
    public static DocumentEnvelope IssueOrderNote(TimeProvider clock, TenantId tenant, TicketDocument document)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(document.Token);
        if (document.Type != OrderNote)
        {
            throw new ArgumentException($"An order's note is a {OrderNote}.", nameof(document));
        }

        var envelope = OfSubject(clock, tenant, document);
        envelope.Raise(new OrderNoteIssued
        {
            EnvelopeId = document.Id.Value,
            SiteId = document.SiteId,
            OrderId = document.TicketId,
            Day = document.Day,
            ContentHash = document.ContentHash,
            PdfHash = document.PdfHash,
            IssuedBy = document.IssuedBy,
            OccurredAt = envelope.IssuedAt,
        });
        return envelope;
    }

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
