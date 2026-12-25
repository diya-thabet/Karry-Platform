namespace Karry.BuildingBlocks.Storage;

/// <summary>What the store holds under a key: size, SHA-256 (base64, as the store computed it) and media type.</summary>
public sealed record BlobHead(long Size, string? Sha256, string ContentType);

/// <summary>What a tablet may upload: content of this SHA-256 (base64) and media type, nothing else.</summary>
public sealed record UploadContent(string Sha256, string ContentType);

/// <summary>
/// A URL the tablet <c>PUT</c>s one blob to, with the headers it must send exactly as given (they are signed: another
/// checksum or type is refused by the store).
/// </summary>
public sealed record PresignedPut(Uri Url, DateTimeOffset ExpiresAt, IReadOnlyDictionary<string, string> Headers);

/// <summary>
/// Evidence blobs (photos, signature strokes; ADR-0032): uploaded by the tablet straight to the store with a pre-signed
/// <c>PUT</c> that names the content's SHA-256, so the store refuses other bytes; read back by <c>HEAD</c> when the
/// command that uses the blob is handled. Keys are built by the server, never taken from the request.
/// </summary>
public interface IEvidenceStore
{
    /// <summary>False when no evidence bucket is configured (the endpoints answer 503).</summary>
    bool Available { get; }

    /// <summary>The object's size, checksum and type, or null when there is none under <paramref name="key"/>.</summary>
    Task<BlobHead?> HeadAsync(string key, CancellationToken cancellationToken);

    /// <summary>A pre-signed <c>PUT</c> for <paramref name="key"/>, only for <paramref name="content"/>.</summary>
    PresignedPut PresignPut(string key, UploadContent content, DateTimeOffset expiresAt);

    /// <summary>
    /// The object under <paramref name="key"/> and its type, or null when there is none: read by the server for a person
    /// it checked (ADR-0038 §2); no URL to it ever leaves the server.
    /// </summary>
    Task<StoredObject?> GetAsync(string key, CancellationToken cancellationToken);
}

public static class EvidenceKeys
{
    /// <summary><c>tenants/{tenant}/devices/{device}/evidence/{sha256 hex}</c>: content-addressed, per tablet (ADR-0032 §1).</summary>
    public static string For(Guid tenant, Guid device, string sha256Hex) => $"tenants/{tenant:D}/devices/{device:D}/evidence/{sha256Hex}";
}

/// <summary>
/// <c>Storage:Evidence</c>. The endpoint and keys are those of <c>Storage</c>; the bucket is separate because it is
/// retained under Object Lock (ADR-0032 §4).
/// </summary>
public sealed class EvidenceStoreOptions
{
    public const string Section = "Storage:Evidence";

    public string? Bucket { get; set; }

    /// <summary>
    /// The store's address as the tablet reaches it, which pre-signed URLs carry (the host is signed). Defaults to
    /// <c>Storage:ServiceUrl</c>, which only works when the API and the tablets see the store at the same address.
    /// </summary>
    public string? PublicUrl { get; set; }

    /// <summary>How long a pre-signed URL can be used (ADR-0032 §2: 15 minutes).</summary>
    public TimeSpan UploadValidFor { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Creates the bucket on first use (local stack, CI), with Object Lock and the CORS rule below. In production the
    /// bucket is infrastructure as code with the same settings.
    /// </summary>
    public bool CreateBucketIfMissing { get; set; }

    /// <summary>
    /// The bucket's default retention, in compliance mode (ADR-0032 §4): nobody, administrators included, can delete or
    /// shorten it before it ends. 5 years until the owner gives the legal period (WP-P0-06); it can only go up.
    /// </summary>
    public int RetentionDays { get; set; } = 1826;

    /// <summary>
    /// Origins of the field app, which <c>PUT</c>s from the browser to the store (CORS). One <c>*</c> per origin is
    /// allowed, for the companies' addresses (<c>http://*.localhost:5174</c> locally).
    /// </summary>
    public IReadOnlyList<string> AllowedOrigins { get; set; } = [];
}
