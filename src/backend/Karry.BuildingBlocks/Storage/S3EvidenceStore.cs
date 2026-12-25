using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace Karry.BuildingBlocks.Storage;

/// <summary>Evidence in one S3 bucket. Signing a URL is local (no call to the store); <c>HEAD</c> asks for the checksum.</summary>
public sealed class S3EvidenceStore : IEvidenceStore, IDisposable
{
    public const string ChecksumHeader = "x-amz-checksum-sha256";

    private readonly string bucket;
    private readonly AmazonS3Client client;
    private readonly AmazonS3Client signer;
    private readonly Protocol protocol;
    private readonly EvidenceStoreOptions evidence;
    private readonly SemaphoreSlim bucketCheck = new(1, 1);
    private bool bucketReady;

    public S3EvidenceStore(ObjectStoreOptions storage, EvidenceStoreOptions evidence)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(evidence);
        bucket = evidence.Bucket ?? throw new ArgumentException("The evidence bucket is not set.", nameof(evidence));
        bucketReady = !evidence.CreateBucketIfMissing;
        this.evidence = evidence;
        client = Client(storage, storage.ServiceUrl);
        var publicUrl = string.IsNullOrWhiteSpace(evidence.PublicUrl) ? storage.ServiceUrl : evidence.PublicUrl;
        signer = Client(storage, publicUrl);
        protocol = publicUrl is not null && publicUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? Protocol.HTTP : Protocol.HTTPS;
    }

    public bool Available => true;

    public Task<BlobHead?> HeadAsync(string key, CancellationToken cancellationToken) =>
        S3ObjectStore.CallAsync(async token =>
        {
            await EnsureBucketAsync(token).ConfigureAwait(false);
            try
            {
                var head = await client.GetObjectMetadataAsync(
                    new GetObjectMetadataRequest { BucketName = bucket, Key = key, ChecksumMode = ChecksumMode.ENABLED }, token).ConfigureAwait(false);
                return new BlobHead(head.ContentLength, head.ChecksumSHA256, head.Headers.ContentType);
            }
            catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return (BlobHead?)null;
            }
        }, cancellationToken);

    public Task<StoredObject?> GetAsync(string key, CancellationToken cancellationToken) =>
        S3ObjectStore.CallAsync(async token =>
        {
            await EnsureBucketAsync(token).ConfigureAwait(false);
            try
            {
                using var response = await client.GetObjectAsync(bucket, key, token).ConfigureAwait(false);
                using var content = new MemoryStream();
                await response.ResponseStream.CopyToAsync(content, token).ConfigureAwait(false);
                return new StoredObject(content.ToArray(), response.Headers.ContentType);
            }
            catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return (StoredObject?)null;
            }
        }, cancellationToken);

    public PresignedPut PresignPut(string key, UploadContent content, DateTimeOffset expiresAt)
    {
        var request = new GetPreSignedUrlRequest
        {
            BucketName = bucket,
            Key = key,
            Verb = HttpVerb.PUT,
            Expires = expiresAt.UtcDateTime,
            ContentType = content.ContentType,
            Protocol = protocol,
        };

        // In the request's headers, the checksum is signed: the store refuses a PUT without it, with another value,
        // or whose bytes do not hash to it (PresignedChecksumTests).
        request.Headers[ChecksumHeader] = content.Sha256;
        var url = signer.GetPreSignedURL(request);
        return new PresignedPut(new Uri(url), expiresAt, new Dictionary<string, string>
        {
            ["Content-Type"] = content.ContentType,
            [ChecksumHeader] = content.Sha256,
        });
    }

    public void Dispose()
    {
        client.Dispose();
        signer.Dispose();
        bucketCheck.Dispose();
    }

    private static AmazonS3Client Client(ObjectStoreOptions storage, string? serviceUrl)
    {
        return new AmazonS3Client(new BasicAWSCredentials(storage.AccessKey, storage.SecretKey), new AmazonS3Config
        {
            ServiceURL = string.IsNullOrWhiteSpace(serviceUrl) ? null : serviceUrl,
            AuthenticationRegion = storage.Region,
            ForcePathStyle = !string.IsNullOrWhiteSpace(serviceUrl),
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            Timeout = S3ObjectStore.AttemptTimeout,
            MaxErrorRetry = 1,
        });
    }

    /// <summary>
    /// Object Lock can only be turned on when the bucket is created; the retention applies to every new object. An
    /// existing bucket is left as it is (its retention is never lowered by a setting).
    /// </summary>
    private async Task CreateBucketAsync(CancellationToken cancellationToken)
    {
        await client.PutBucketAsync(new PutBucketRequest { BucketName = bucket, ObjectLockEnabledForBucket = true }, cancellationToken).ConfigureAwait(false);
        await client.PutObjectLockConfigurationAsync(new PutObjectLockConfigurationRequest
        {
            BucketName = bucket,
            ObjectLockConfiguration = new ObjectLockConfiguration
            {
                ObjectLockEnabled = ObjectLockEnabled.Enabled,
                Rule = new ObjectLockRule { DefaultRetention = new DefaultRetention { Mode = ObjectLockRetentionMode.Compliance, Days = evidence.RetentionDays } },
            },
        }, cancellationToken).ConfigureAwait(false);
        if (evidence.AllowedOrigins.Count > 0)
        {
            await client.PutCORSConfigurationAsync(new PutCORSConfigurationRequest
            {
                BucketName = bucket,
                Configuration = new CORSConfiguration
                {
                    Rules =
                    [
                        new CORSRule
                        {
                            AllowedOrigins = [.. evidence.AllowedOrigins],
                            AllowedMethods = ["PUT"],
                            AllowedHeaders = ["content-type", ChecksumHeader],
                            MaxAgeSeconds = 3600,
                        },
                    ],
                },
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task EnsureBucketAsync(CancellationToken cancellationToken)
    {
        if (bucketReady)
        {
            return;
        }

        await bucketCheck.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var buckets = await client.ListBucketsAsync(cancellationToken).ConfigureAwait(false);
            if (!(buckets.Buckets ?? []).Any(b => b.BucketName == bucket))
            {
                await CreateBucketAsync(cancellationToken).ConfigureAwait(false);
            }

            bucketReady = true;
        }
        finally
        {
            bucketCheck.Release();
        }
    }
}
