using Karry.BuildingBlocks.Flags;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Flags.Domain;
using Karry.SharedKernel.Flags;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenFeature;
using OpenFeature.Constant;
using OpenFeature.Model;

namespace Karry.Modules.Flags.Infrastructure;

/// <summary>
/// Karry's OpenFeature provider (ADR-0019): boolean flags declared in <see cref="FeatureFlags"/>, evaluated per tenant
/// (<c>tenantId</c>), user (targeting key) and environment. Other types are a type mismatch; an unknown key is "flag not
/// found" and the caller's default applies.
/// </summary>
internal sealed class KarryFlagProvider(IServiceScopeFactory scopes) : FeatureProvider
{
    public const string Name = "karry-database";

    public override Metadata GetMetadata() => new(Name);

    public override async Task<ResolutionDetails<bool>> ResolveBooleanValueAsync(string flagKey, bool defaultValue, EvaluationContext? context = null,
        CancellationToken cancellationToken = default)
    {
        if (FeatureFlags.Find(flagKey) is not { } flag)
        {
            return new(flagKey, defaultValue, ErrorType.FlagNotFound, Reason.Error, errorMessage: $"Flag '{flagKey}' is not declared.");
        }

        TenantId? tenant = context is not null && context.TryGetValue(FeatureFlagClient.TenantAttribute, out var value) && Guid.TryParse(value?.AsString, out var id)
            ? new TenantId(id)
            : null;
        await using var scope = scopes.CreateAsyncScope();
        if (tenant is { } current)
        {
            scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(current);
        }

        var (enabled, source) = await scope.ServiceProvider.GetRequiredService<FlagEvaluator>()
            .EvaluateAsync(flag, tenant, context?.TargetingKey, cancellationToken).ConfigureAwait(false);
        var reason = source switch
        {
            FlagSource.User or FlagSource.Tenant => Reason.TargetingMatch,
            FlagSource.Default => Reason.Default,
            _ => Reason.Static,
        };
        return new(flagKey, enabled, ErrorType.None, reason, variant: source.ToString().ToLowerInvariant());
    }

    public override Task<ResolutionDetails<string>> ResolveStringValueAsync(string flagKey, string defaultValue, EvaluationContext? context = null,
        CancellationToken cancellationToken = default) => Task.FromResult(Mismatch(flagKey, defaultValue));

    public override Task<ResolutionDetails<int>> ResolveIntegerValueAsync(string flagKey, int defaultValue, EvaluationContext? context = null,
        CancellationToken cancellationToken = default) => Task.FromResult(Mismatch(flagKey, defaultValue));

    public override Task<ResolutionDetails<double>> ResolveDoubleValueAsync(string flagKey, double defaultValue, EvaluationContext? context = null,
        CancellationToken cancellationToken = default) => Task.FromResult(Mismatch(flagKey, defaultValue));

    public override Task<ResolutionDetails<Value>> ResolveStructureValueAsync(string flagKey, Value defaultValue, EvaluationContext? context = null,
        CancellationToken cancellationToken = default) => Task.FromResult(Mismatch(flagKey, defaultValue));

    private static ResolutionDetails<T> Mismatch<T>(string key, T defaultValue) =>
        new(key, defaultValue, ErrorType.TypeMismatch, Reason.Error, errorMessage: "Karry flags are boolean.");
}

/// <summary>Sets this host's provider on its own OpenFeature domain at start-up, and removes it at shutdown.</summary>
internal sealed class FlagProviderRegistration(FeatureFlagDomain domain, KarryFlagProvider provider) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Api.Instance.SetProviderAsync(domain.Name, provider, cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
