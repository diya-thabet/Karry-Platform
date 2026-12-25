using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Karry.BuildingBlocks.Storage;

public static class ObjectStoreRegistration
{
    /// <summary>The S3 store when <c>Storage:Bucket</c> is set, else one that reports itself unavailable. A store registered before wins (tests).</summary>
    public static IServiceCollection AddObjectStore(this IServiceCollection services, IConfiguration configuration)
    {
        var options = new ObjectStoreOptions();
        configuration.GetSection(ObjectStoreOptions.Section).Bind(options);
        if (string.IsNullOrWhiteSpace(options.Bucket))
        {
            services.TryAddSingleton<IObjectStore, UnavailableObjectStore>();
        }
        else
        {
            services.TryAddSingleton<IObjectStore>(_ => new S3ObjectStore(options));
        }

        return services;
    }
}

internal sealed class UnavailableObjectStore : IObjectStore
{
    public bool Available => false;

    public Task PutAsync(string key, byte[] content, string contentType, CancellationToken cancellationToken) => throw Unavailable();

    public Task<StoredObject?> GetAsync(string key, CancellationToken cancellationToken) => throw Unavailable();

    public Task DeleteAsync(string key, CancellationToken cancellationToken) => throw Unavailable();

    private static InvalidOperationException Unavailable() => new($"{ObjectStoreOptions.Section}:Bucket is not configured.");
}
