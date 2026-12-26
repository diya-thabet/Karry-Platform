using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Karry.SharedKernel.Canonical;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Trust.Domain;

/// <summary>Where an entry stands: after the entry with this hash, in this tenant's chain, at this sequence.</summary>
public sealed record ChainPosition(string PreviousHash, TenantId Tenant, long Sequence);

/// <summary>What an entry's hash covers of its event.</summary>
public sealed record HashedEvent(string EventType, string PayloadHash, DateTimeOffset OccurredAt);

/// <summary>
/// The ledger's hash chain (ADR-0008, US-P1-AUD-01), specified exactly so any auditor can recompute it:
/// <code>
/// payload_hash = hex(SHA-256(RFC 8785 canonical payload, UTF-8))
/// entry_hash   = hex(SHA-256(UTF-8(prev_hash "\n" tenant_id "\n" seq "\n" event_type "\n" payload_hash "\n" occurred_at)))
/// </code>
/// Hashes are lowercase hex (64 characters); <c>tenant_id</c> is the lowercase hyphenated UUID; <c>seq</c> is decimal
/// without leading zeros, starting at 1; <c>occurred_at</c> is UTC <c>yyyy-MM-ddTHH:mm:ss.ffffffZ</c> (microseconds,
/// PostgreSQL's precision). The first entry's <c>prev_hash</c> is <see cref="Genesis"/>. The newline separator
/// cannot occur inside any field, so the encoding is unambiguous.
/// </summary>
public static class LedgerHash
{
    public static readonly string Genesis = new('0', 64);

    public static string OfPayload(string canonicalPayload) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalPayload)));

    public static string OfEntry(ChainPosition position, HashedEvent content)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentOutOfRangeException.ThrowIfLessThan(position.Sequence, 1);
        if (content.EventType.Contains('\n', StringComparison.Ordinal))
        {
            throw new ArgumentException("Event type cannot contain a newline.", nameof(content));
        }

        var material = string.Join('\n',
            position.PreviousHash,
            position.Tenant.Value.ToString("D"),
            position.Sequence.ToString(CultureInfo.InvariantCulture),
            content.EventType,
            content.PayloadHash,
            Timestamp(content.OccurredAt));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }

    /// <summary>Canonical payload text stored in the ledger (strict RFC 8785: exact numbers only).</summary>
    public static string CanonicalPayload(string json) => JsonCanonicalizer.CanonicalText(json);

    /// <summary>Truncated to whole microseconds, as stored by PostgreSQL: the hash must be recomputable from the row.</summary>
    public static DateTimeOffset ToStoragePrecision(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - (utc.Ticks % 10), TimeSpan.Zero);
    }

    public static string Timestamp(DateTimeOffset value) =>
        ToStoragePrecision(value).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);
}
