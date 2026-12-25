using System.Collections.Concurrent;
using Karry.BuildingBlocks.Entitlements;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Tenancy;

namespace Karry.Modules.Notifications.Tests;

/// <summary>Billing, as far as the messages' quota reads it: a company's monthly limit, or none.</summary>
public sealed class MessagePlans : IEntitlementResolver
{
    public ConcurrentDictionary<Guid, int> Monthly { get; } = new();

    public ValueTask<TenantEntitlements> ResolveAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        var limits = Monthly.TryGetValue(tenant.Value, out var limit)
            ? new Dictionary<string, int> { [Limits.MessagesPerMonth] = limit }
            : [];
        return ValueTask.FromResult(new TenantEntitlements { PlanCode = "test", PlanVersion = 1, Status = "active", Limits = limits, Sites = 1 });
    }
}
