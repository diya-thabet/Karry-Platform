using System.Security.Cryptography;
using System.Text;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Documents.Domain;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Tenancy.Contracts;
using Karry.SharedKernel.Results;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Documents.Application;

/// <summary>
/// The company and token hash of an envelope, readable without a company (ADR-0040 §4): the public page knows only the
/// envelope ID and the token. Written with the envelope, in the same transaction.
/// </summary>
public interface IVerificationKeys
{
    Task<VerificationKey?> FindAsync(Guid envelopeId, CancellationToken cancellationToken);
}

/// <summary>The current company's envelope by ID (RLS).</summary>
public interface IEnvelopeReader
{
    Task<DocumentEnvelope?> FindAsync(Guid envelopeId, CancellationToken cancellationToken);
}

/// <summary>The server's signature of a verified document, once the Workers signed it.</summary>
public sealed record DocumentSignature(string KeyId, string Value, DateTimeOffset SignedAt);

/// <summary>
/// What the public page shows of a genuine document (ADR-0040 §4, US-P2-SIG-06): what and whose it is, its hashes and
/// its signature, no person's name. <c>PdfMatches</c> answers a PDF hash the visitor sent (TC-P2-DOC-002), null if none.
/// <c>ShiftDate</c> is the document's day; <c>ShiftCode</c> is a shift report's (empty for a document of no shift, so the
/// contract stays as it was), <c>Reference</c> a ticket's number.
/// </summary>
public sealed record VerifiedDocument(
    Guid EnvelopeId,
    string Type,
    string Company,
    string SiteCode,
    string SiteName,
    DateOnly ShiftDate,
    string ShiftCode,
    DateTimeOffset IssuedAt,
    string ContentHash,
    string PdfHash,
    DocumentSignature? Signature,
    bool? PdfMatches)
{
    /// <summary>The reference the document prints (a scale ticket's number); null for a shift report.</summary>
    public string? Reference { get; init; }
}

/// <summary>
/// Public verification (ADR-0040 §4, TC-P2-SIG-005): an envelope ID and its token give the document; every miss (an ID
/// that is not one, an unknown envelope, a wrong token) gets the same "not found" after the same work: one read of the
/// key and the token's hash compared in constant time, against a stand-in when the envelope does not exist. Only a
/// match reads the company's data, in a scope of its own set to that company.
/// </summary>
public sealed class DocumentVerification(IVerificationKeys keys, IServiceScopeFactory scopes)
{
    public const int MaxTokenLength = 64;

    public static readonly Error NotFound = Error.NotFound("documents.not_found", "No document matches this address. Check the link or the QR code.");

    // Compared when the envelope does not exist, so a miss costs what a wrong token costs.
    private static readonly byte[] StandIn = SHA256.HashData("karry:no-envelope"u8);

    public async Task<Result<VerifiedDocument>> VerifyAsync(string? envelopeId, string? token, string? pdfHash, CancellationToken cancellationToken)
    {
        var id = Guid.TryParse(envelopeId, out var parsed) ? parsed : Guid.Empty;
        var key = id == Guid.Empty ? null : await keys.FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (!Matches(key, token) || key is null)
        {
            return NotFound;
        }

        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(key.TenantId));
        var envelope = await scope.ServiceProvider.GetRequiredService<IEnvelopeReader>().FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (envelope is null)
        {
            return NotFound;
        }

        var document = await DescribedAsync(envelope, scope.ServiceProvider, cancellationToken).ConfigureAwait(false);
        return document with { PdfMatches = PdfMatches(envelope, pdfHash) };
    }

    /// <summary>
    /// Whether the token is the envelope's. Without an envelope the token's hash is compared with the stand-in all the
    /// same (a miss costs what a wrong token costs), and the caller refuses whatever the answer is.
    /// </summary>
    private static bool Matches(VerificationKey? key, string? token)
    {
        var usable = token is { Length: > 0 and <= MaxTokenLength };
        var given = SHA256.HashData(Encoding.UTF8.GetBytes(usable ? token! : string.Empty));
        var expected = key is null ? StandIn : Convert.FromHexString(key.TokenHash);
        return CryptographicOperations.FixedTimeEquals(given, expected) && usable;
    }

    /// <summary>What the page shows of the envelope, read in its company's scope.</summary>
    private static async Task<VerifiedDocument> DescribedAsync(DocumentEnvelope envelope, IServiceProvider services, CancellationToken cancellationToken)
    {
        var company = await services.GetRequiredService<ITenantDirectory>().FindAsync(envelope.TenantId, cancellationToken).ConfigureAwait(false);
        var site = envelope.SiteId is { } siteId
            ? await services.GetRequiredService<ISiteDirectory>().FindAsync(siteId, cancellationToken).ConfigureAwait(false)
            : null;
        return new VerifiedDocument(
            envelope.Id.Value, envelope.Type, company?.Name ?? string.Empty, site?.Code ?? string.Empty, site?.Name ?? string.Empty,
            envelope.ShiftDate, envelope.ShiftCode ?? string.Empty, envelope.IssuedAt, envelope.ContentHash, envelope.PdfHash, SignatureOf(envelope), PdfMatches: null)
        {
            Reference = envelope.Reference,
        };
    }

    private static DocumentSignature? SignatureOf(DocumentEnvelope envelope) =>
        envelope is { Signature: { } value, SignatureKeyId: { } keyId, SignedAt: { } signedAt } ? new DocumentSignature(keyId, value, signedAt) : null;

    /// <summary>Whether the visitor's PDF is the one issued; null when they sent none.</summary>
    private static bool? PdfMatches(DocumentEnvelope envelope, string? pdfHash) =>
        string.IsNullOrWhiteSpace(pdfHash) ? null : string.Equals(Normalized(pdfHash), envelope.PdfHash, StringComparison.Ordinal);

    /// <summary>A PDF hash as the envelope keeps it: <c>sha256:</c> and lower-case hex; a bare hex digest is accepted.</summary>
    private static string Normalized(string hash)
    {
        var trimmed = hash.Trim().ToLowerInvariant();
        return trimmed.StartsWith("sha256:", StringComparison.Ordinal) ? trimmed : "sha256:" + trimmed;
    }
}
