using System.Collections.Concurrent;
using Karry.Modules.Flags.Application;
using Karry.Modules.Flags.Domain;
using Karry.SharedKernel.Flags;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.Caching.Memory;

namespace Karry.Modules.Flags.Infrastructure;

/// <summary>
/// Evaluates flags from the cached platform values and the tenant's overrides (≤ 60 s, forgotten on change; ADR-0019).
/// Scoped: the tenant's overrides are read in the scope's tenant context (RLS).
/// </summary>
internal sealed class FlagEvaluator(IFlagStore store, FlagOperations operations, IMemoryCache cache, FlagCacheGenerations generations)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    public async Task<(bool Value, FlagSource Source)> EvaluateAsync(FlagDefinition flag, TenantId? tenant, string? subject, CancellationToken cancellationToken)
    {
        var platform = await CachedAsync(("platform", (TenantId?)null, generations.Of(null)), async () =>
            (await store.PlatformAsync(cancellationToken).ConfigureAwait(false)).Where(f => f.Value is not null).ToDictionary(f => f.Key, f => f.Value!.Value, StringComparer.Ordinal))
            .ConfigureAwait(false);
        var overrides = tenant is null
            ? new Dictionary<(string, string), bool>()
            : await CachedAsync(("tenant", tenant, generations.Of(tenant)), async () =>
                (await store.TenantAsync(cancellationToken).ConfigureAwait(false)).Where(f => f.Value is not null).ToDictionary(f => (f.Key, f.Subject), f => f.Value!.Value))
                .ConfigureAwait(false);

        return FlagRules.Evaluate(flag, new FlagLevels(
            operations.EnvironmentValue(flag), Lookup(platform, flag.Key), Lookup(overrides, (flag.Key, string.Empty)),
            string.IsNullOrEmpty(subject) ? null : Lookup(overrides, (flag.Key, subject))));
    }

    private static bool? Lookup<TKey>(Dictionary<TKey, bool> values, TKey key)
        where TKey : notnull => values.TryGetValue(key, out var value) ? value : null;

    private async Task<T> CachedAsync<T>(object key, Func<Task<T>> load)
        where T : class
    {
        if (cache.TryGetValue(key, out T? cached) && cached is not null)
        {
            return cached;
        }

        var loaded = await load().ConfigureAwait(false);
        cache.Set(key, loaded, Lifetime);
        return loaded;
    }
}

/// <summary>Generations in the cache keys: platform-wide (null) and per tenant. A platform change also moves every tenant's.</summary>
internal sealed class FlagCacheGenerations : IFlagCache
{
    private readonly ConcurrentDictionary<TenantId, long> tenants = new();
    private long platform;

    public long Of(TenantId? tenant) => tenant is { } id ? tenants.GetValueOrDefault(id) : Interlocked.Read(ref platform);

    public void Forget(TenantId? tenant)
    {
        if (tenant is { } id)
        {
            tenants.AddOrUpdate(id, 1, (_, generation) => generation + 1);
        }
        else
        {
            Interlocked.Increment(ref platform);
        }
    }
}
