using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Karry.SharedKernel.Canonical;

// Patterns end in \z and use [0-9], not $ and \d: in .NET, $ also matches before a final newline and \d matches
// any Unicode digit, unlike the same patterns in JavaScript.

namespace Karry.Modules.Trust.Contracts;

/// <summary>
/// Signature envelope v1 (ADR-0033 §1): the members a tablet signs for a record. Optional members are absent, never
/// <c>null</c>, and no other member is allowed, so the canonical text is unambiguous; a new member means envelope v2.
/// The rules are those of <c>envelopeProblem</c> in <c>@karry/crypto</c>, and both pass
/// <c>tests/vectors/signature-envelope.json</c> (an independent Python implementation), so a tablet never signs an
/// envelope the server would refuse.
/// </summary>
public static partial class SignatureEnvelopes
{
    public const int MaxEvidence = 20;

    private static readonly string[] Top = ["v", "envelopeId", "recordType", "recordId", "recordVersion", "payloadHash", "signer", "context"];
    private static readonly string[] TopOptional = ["evidence", "handwritten"];

    /// <summary>
    /// The rules after the members' check, in order: the first that fails names the problem. Each reads only members the
    /// earlier ones checked (the geo rule runs once the context is valid).
    /// </summary>
    private static readonly (string Rule, Func<JsonElement, bool> Valid)[] Rules =
    [
        ("v", e => IsVersion1(e.GetProperty("v"))),
        ("id", e => IsUuid(e.GetProperty("envelopeId")) && IsUuid(e.GetProperty("recordId"))),
        ("recordType", e => Matches(e.GetProperty("recordType"), RecordType(), 100)),
        ("recordVersion", e => IsSafeInteger(e.GetProperty("recordVersion"), out var version) && version >= 1),
        ("payloadHash", e => IsHash(e.GetProperty("payloadHash"))),
        ("evidence", e => !e.TryGetProperty("evidence", out var evidence) || IsEvidence(evidence)),
        ("handwritten", e => !e.TryGetProperty("handwritten", out var handwritten) || IsHandwritten(handwritten)),
        ("signer", e => IsSigner(e.GetProperty("signer"))),
        ("context", e => IsContext(e.GetProperty("context"))),
        ("geo", e => !e.GetProperty("context").TryGetProperty("geo", out var geo) || IsGeo(geo)),
    ];

    /// <summary>Why <paramref name="envelope"/> is not a valid envelope v1 (a short rule name), or <c>null</c> when it is.</summary>
    public static string? Problem(JsonElement envelope) =>
        Shape(envelope, Top, TopOptional) ? Rules.FirstOrDefault(rule => !rule.Valid(envelope)).Rule : "members";

    private static bool IsVersion1(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var version) && version == 1;

    /// <summary>1 to <see cref="MaxEvidence"/> content hashes, none twice.</summary>
    private static bool IsEvidence(JsonElement evidence) =>
        evidence.ValueKind == JsonValueKind.Array && evidence.GetArrayLength() is > 0 and <= MaxEvidence && AreDistinctHashes(evidence);

    private static bool AreDistinctHashes(JsonElement list)
    {
        var items = list.EnumerateArray().ToList();
        return items.All(IsHash) && items.Select(item => item.GetString()).Distinct(StringComparer.Ordinal).Count() == items.Count;
    }

    private static bool IsHandwritten(JsonElement handwritten) =>
        Shape(handwritten, ["strokesHash", "imageHash"]) && IsHash(handwritten.GetProperty("strokesHash")) && IsHash(handwritten.GetProperty("imageHash"));

    private static bool IsSigner(JsonElement signer) =>
        Shape(signer, ["userId", "role", "deviceId"])
        && new[] { IsUuid(signer.GetProperty("userId")), IsUuid(signer.GetProperty("deviceId")), IsText(signer.GetProperty("role"), 50) }.All(ok => ok);

    private static bool IsContext(JsonElement context) =>
        Shape(context, ["deviceTime", "appVersion"], ["geo"]) && Matches(context.GetProperty("deviceTime"), DeviceTime(), 40)
        && IsText(context.GetProperty("appVersion"), 40);

    private static bool IsGeo(JsonElement geo) =>
        Shape(geo, ["lat", "lon", "acc"])
        && new[] { InRange(geo.GetProperty("lat"), -90, 90), InRange(geo.GetProperty("lon"), -180, 180), InRange(geo.GetProperty("acc"), 0, 100_000) }.All(ok => ok);

    /// <summary>The RFC 8785 text the device signed (UTF-8).</summary>
    public static byte[] Canonical(JsonElement envelope) => JsonCanonicalizer.Canonicalize(envelope);

    /// <summary><c>sha256:</c> + hex of SHA-256 over the canonical form: how the ledger and the countersignature name it.</summary>
    public static string Hash(JsonElement envelope) => HashOf(Canonical(envelope));

    /// <summary>The <c>payloadHash</c> of a record's payload: SHA-256 over its RFC 8785 form.</summary>
    public static string PayloadHash(JsonElement payload) => HashOf(JsonCanonicalizer.Canonicalize(payload));

    /// <summary>
    /// Whether <paramref name="deviceSignature"/> (ES256, IEEE P1363, base64url) is the device's signature over the
    /// envelope; a malformed envelope never verifies. <paramref name="x"/> and <paramref name="y"/> are the device's
    /// P-256 public point, as stored at enrolment.
    /// </summary>
    public static bool VerifyDevice(JsonElement envelope, ReadOnlySpan<byte> x, ReadOnlySpan<byte> y, string deviceSignature)
    {
        ArgumentNullException.ThrowIfNull(deviceSignature);
        if (Problem(envelope) is not null)
        {
            return false;
        }

        Span<byte> signature = stackalloc byte[75];
        if (Base64Url.DecodeFromChars(deviceSignature, signature, out var consumed, out var written) != System.Buffers.OperationStatus.Done
            || consumed != deviceSignature.Length || written != 64)
        {
            return false;
        }

        using var key = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = x.ToArray(), Y = y.ToArray() } });
        return key.VerifyData(Canonical(envelope), signature[..64], HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    private static string HashOf(byte[] canonical) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(canonical));

    /// <summary>The members of <paramref name="value"/> are exactly <paramref name="required"/> plus any of <paramref name="optional"/>.</summary>
    private static bool Shape(JsonElement value, string[] required, string[]? optional = null)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var names = value.EnumerateObject().Select(p => p.Name).ToList();
        return required.All(names.Contains) && names.All(n => required.Contains(n) || (optional?.Contains(n) ?? false));
    }

    private static bool IsText(JsonElement value, int max) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text && text.Length <= max;

    private static bool Matches(JsonElement value, Regex pattern, int max) =>
        IsText(value, max) && pattern.IsMatch(value.GetString()!);

    private static bool IsUuid(JsonElement value) => Matches(value, Uuid(), 36);

    private static bool IsHash(JsonElement value) => Matches(value, ContentHash(), 71);

    private static bool IsSafeInteger(JsonElement value, out long result)
    {
        result = 0;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number))
        {
            return false;
        }

        if (!double.IsInteger(number) || Math.Abs(number) > 9_007_199_254_740_991)
        {
            return false;
        }

        result = (long)number; // exact: a whole number within ±(2^53 - 1)
        return true;
    }

    private static bool InRange(JsonElement value, double min, double max) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && IsWithin(number, min, max);

    private static bool IsWithin(double number, double min, double max) => double.IsFinite(number) && number >= min && number <= max;

    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Uuid();

    [GeneratedRegex("^sha256:[0-9a-f]{64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ContentHash();

    [GeneratedRegex("^[a-z][a-z0-9_]*\\.[a-z][a-z0-9_]*\\z", RegexOptions.CultureInvariant)]
    private static partial Regex RecordType();

    [GeneratedRegex("^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\\.[0-9]{1,7})?(Z|[+-][0-9]{2}:[0-9]{2})\\z", RegexOptions.CultureInvariant)]
    private static partial Regex DeviceTime();
}

/// <summary>
/// The handwritten signature images of stored envelopes, for documents that print them (the shift report, ADR-0040):
/// the evidence hash of each envelope's image (the image itself is read from the evidence store). Envelopes without a
/// handwritten signature, unknown or of another company (RLS), are left out.
/// </summary>
public interface IEnvelopeImages
{
    Task<IReadOnlyDictionary<Guid, string>> ImageHashesAsync(IReadOnlyCollection<Guid> envelopeIds, CancellationToken cancellationToken);
}
