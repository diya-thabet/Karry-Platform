using System.Collections.Frozen;

namespace Karry.SharedKernel.Entitlements;

/// <summary>
/// What a tenant may use right now (ADR-0023): plan version + add-ons + overrides + subscription state, resolved
/// by the Billing module. <c>Limits</c>: a limit not present is unlimited; per-site limits are per site, the tenant's
/// total is the value × <c>Sites</c> (plus <c>ExtraAssets</c> for assets).
/// </summary>
public sealed record TenantEntitlements
{
    public required string PlanCode { get; init; }

    public required int PlanVersion { get; init; }

    public required string Status { get; init; }

    public DateTimeOffset? TrialEndsAt { get; init; }

    public IReadOnlySet<string> Features { get; init; } = FrozenSet<string>.Empty;

    public IReadOnlyDictionary<string, int> Limits { get; init; } = FrozenDictionary<string, int>.Empty;

    public required int Sites { get; init; }

    public int ExtraAssets { get; init; }

    public bool Includes(string feature) => Features.Contains(feature);

    /// <summary>
    /// The limit a usage metric is held against: the sites bought for <see cref="Metrics.Sites"/> (ADR-0024), else the
    /// tenant-wide total of its plan limit (<see cref="Metrics.LimitOf"/>); null when nothing limits it.
    /// </summary>
    public long? MetricLimit(string metric) => metric == Metrics.Sites
        ? Sites
        : Metrics.LimitOf(metric) is { } limit ? TotalLimit(limit) : null;

    /// <summary>The tenant-wide limit of <paramref name="limit"/>, or null when unlimited.</summary>
    public long? TotalLimit(string limit) => Limits.TryGetValue(limit, out var value)
        ? limit switch
        {
            Entitlements.Limits.AssetsPerSite => ((long)value * Sites) + ExtraAssets,
            Entitlements.Limits.EdgeAgentsPerSite => (long)value * Sites,
            _ => value,
        }
        : null;
}
