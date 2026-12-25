using System.Collections.Concurrent;
using Karry.BuildingBlocks.Tenancy;

namespace Karry.Modules.Tenancy.Tests;

/// <summary>Companies that another module (Inventory) says hold something worth money, and in which currency.</summary>
public sealed class ValuedCompanies(ITenantContext tenant, ConcurrentDictionary<Guid, string> currencyOf) : Contracts.ICompanyCurrencyUse
{
    public Task<bool> IsValuedInAnotherAsync(string currency, CancellationToken cancellationToken) =>
        Task.FromResult(currencyOf.TryGetValue(tenant.Current!.Value.Value, out var held) && held != currency);
}
