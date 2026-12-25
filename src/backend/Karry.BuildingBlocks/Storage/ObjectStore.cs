namespace Karry.BuildingBlocks.Storage;

/// <summary>A stored file: its bytes and media type.</summary>
public sealed record StoredObject(byte[] Content, string ContentType);

/// <summary>
/// Files of the company kept out of the database (photos, documents): S3-compatible object storage (SeaweedFS locally,
/// ADR-0026). Keys start with the tenant (<see cref="ObjectKeys.ForTenant"/>); the module checks access before reading.
/// </summary>
public interface IObjectStore
{
    /// <summary>False when no storage is configured (the endpoints answer 503 instead of failing later).</summary>
    bool Available { get; }

    Task PutAsync(string key, byte[] content, string contentType, CancellationToken cancellationToken);

    /// <summary>The object, or null when there is none under <paramref name="key"/>.</summary>
    Task<StoredObject?> GetAsync(string key, CancellationToken cancellationToken);

    /// <summary>Removes the object; no error when it is already gone.</summary>
    Task DeleteAsync(string key, CancellationToken cancellationToken);
}

public static class ObjectKeys
{
    /// <summary><c>tenants/{tenant}/{module}/{path}</c>: one prefix per company, so its files can be listed, exported or erased together.</summary>
    public static string ForTenant(Guid tenant, string module, string path) => $"tenants/{tenant:D}/{module}/{path}";
}

/// <summary>
/// The storage is configured but does not answer (stopped, unreachable, overloaded): a temporary state, which the API
/// reports as 503 <c>server.unavailable</c> with <c>Retry-After</c> (hardening plan H-R4), never as an unexpected error.
/// </summary>
public sealed class ObjectStoreUnavailableException : Exception
{
    public ObjectStoreUnavailableException()
    {
    }

    public ObjectStoreUnavailableException(string message)
        : base(message)
    {
    }

    public ObjectStoreUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Section <c>Storage</c>: the bucket for company files (not the anchor bucket, which has Object Lock).</summary>
public sealed class ObjectStoreOptions
{
    public const string Section = "Storage";

    /// <summary>S3-compatible endpoint (local SeaweedFS); empty for AWS S3.</summary>
    public string? ServiceUrl { get; set; }

    public string? Bucket { get; set; }

    public string Region { get; set; } = "us-east-1";

    public string? AccessKey { get; set; }

    public string? SecretKey { get; set; }

    /// <summary>Local development: create the bucket on first use.</summary>
    public bool CreateBucketIfMissing { get; set; }
}
