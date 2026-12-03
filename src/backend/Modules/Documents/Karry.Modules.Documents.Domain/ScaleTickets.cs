using System.Security.Cryptography;
using System.Text.Json;
using Karry.SharedKernel.Canonical;

namespace Karry.Modules.Documents.Domain;

/// <summary>A site as a document prints it.</summary>
public sealed record DocumentSite(string Code, string Name);

/// <summary>One printed line of a ticket: its code (the renderer gives it a label in the reader's language) and its value.</summary>
public sealed record TicketLine(string Code, string Value);

/// <summary>
/// What a scale ticket's PDF says (ADR-0044, ADR-0040 §3), exactly as its reader sees it: the company, the site, the
/// ticket's reference, and its lines in order. A line the reader's role may not see (the price) is absent or masked, so
/// two readers may get two contents; each issued document is bound to its own. Its hash is printed under the QR. The
/// same ticket's delivery note (ADR-0051 §4) is a content of its own type, so its hash is never a ticket's.
/// </summary>
public sealed record ScaleTicketContent(string Company, DocumentSite Site, string Reference, IReadOnlyList<TicketLine> Lines)
{
    /// <summary><see cref="DocumentEnvelope.ScaleTicket"/>, or <see cref="DocumentEnvelope.DeliveryNote"/>.</summary>
    public string Type { get; init; } = DocumentEnvelope.ScaleTicket;

    /// <summary>The content in its canonical form (RFC 8785): the same content always gives the same bytes.</summary>
    public byte[] Canonical() => JsonCanonicalizer.Canonicalize(JsonSerializer.Serialize(new
    {
        type = Type,
        company = Company,
        site = new { code = Site.Code, name = Site.Name },
        reference = Reference,
        lines = Lines.Select(line => new[] { line.Code, line.Value }),
    }));

    /// <summary>The content hash, <c>sha256:</c> and 64 lower-case hex digits, as the PDF and the envelope carry it.</summary>
    public string Hash() => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Canonical()));
}
