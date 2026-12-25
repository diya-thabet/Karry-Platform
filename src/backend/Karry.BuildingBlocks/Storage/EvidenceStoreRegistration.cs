using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Karry.BuildingBlocks.Storage;

public static class EvidenceStoreRegistration
{
    /// <summary>The S3 store when <c>Storage:Evidence:Bucket</c> is set, else one that reports itself unavailable. A store registered before wins (tests).</summary>
    public static IServiceCollection AddEvidenceStore(this IServiceCollection services, IConfiguration configuration)
    {
        var storage = new ObjectStoreOptions();
        configuration.GetSection(ObjectStoreOptions.Section).Bind(storage);
        var evidence = new EvidenceStoreOptions();
        configuration.GetSection(EvidenceStoreOptions.Section).Bind(evidence);
        services.TryAddSingleton(evidence);
        if (string.IsNullOrWhiteSpace(evidence.Bucket))
        {
            services.TryAddSingleton<IEvidenceStore, UnavailableEvidenceStore>();
        }
        else
        {
            services.TryAddSingleton<IEvidenceStore>(_ => new S3EvidenceStore(storage, evidence));
        }

        return services;
    }
}

internal sealed class UnavailableEvidenceStore : IEvidenceStore
{
    public bool Available => false;

    public Task<BlobHead?> HeadAsync(string key, CancellationToken cancellationToken) => throw Unavailable();

    public PresignedPut PresignPut(string key, UploadContent content, DateTimeOffset expiresAt) => throw Unavailable();

    public Task<StoredObject?> GetAsync(string key, CancellationToken cancellationToken) => throw Unavailable();

    private static InvalidOperationException Unavailable() => new($"{EvidenceStoreOptions.Section}:Bucket is not configured.");
}
