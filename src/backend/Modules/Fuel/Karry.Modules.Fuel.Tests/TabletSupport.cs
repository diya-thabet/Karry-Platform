using System.Collections.Concurrent;
using System.Security.Cryptography;
using Karry.BuildingBlocks.Devices;
using Karry.Modules.Identity.Contracts;
using Karry.Testing;

namespace Karry.Modules.Fuel.Tests;

/// <summary>The tablets the tests enrolled, each with its public key; every assertion ID is accepted once.</summary>
public sealed class TestDevices : IDeviceDirectory
{
    private readonly ConcurrentDictionary<Guid, DeviceKey> keys = new();
    private readonly ConcurrentDictionary<string, bool> seen = new();

    public void Add(TestTablet tablet)
    {
        ArgumentNullException.ThrowIfNull(tablet);
        var (x, y) = tablet.PublicKey;
        keys[tablet.Id] = new DeviceKey(tablet.Id, tablet.Site, new ECPoint { X = x, Y = y }, Revoked: false);
    }

    public Task<DeviceKey?> FindAsync(Guid deviceId, CancellationToken cancellationToken) => Task.FromResult(keys.GetValueOrDefault(deviceId));

    public Task<bool> RememberAssertionAsync(Guid deviceId, string assertionId, DateTimeOffset expiresAt, CancellationToken cancellationToken) =>
        Task.FromResult(seen.TryAdd($"{deviceId:N}:{assertionId}", true));
}

/// <summary>Office accounts linked to a field account (Identity's answer for separation of duties), by subject.</summary>
public sealed class TestReviewers : IReviewers
{
    private readonly ConcurrentDictionary<string, Guid> links = new();

    public void Link(string subject, Guid fieldAccount) => links[subject] = fieldAccount;

    public Task<Guid?> FieldAccountOfAsync(string subject, CancellationToken cancellationToken) =>
        Task.FromResult(links.TryGetValue(subject, out var field) ? field : (Guid?)null);
}

/// <summary>Everyone may sign on every site, except the people a test turns away (deactivated, say).</summary>
public sealed class TestSigners : IFieldSigners
{
    private readonly ConcurrentDictionary<Guid, bool> refused = new();

    public void TurnAway(Guid person) => refused[person] = true;

    public Task<FieldSignerRefusal?> RefusalAsync(Guid userId, Guid siteId, CancellationToken cancellationToken) =>
        Task.FromResult(refused.ContainsKey(userId) ? new FieldSignerRefusal(FieldSignerRefusals.Deactivated, DateTimeOffset.UtcNow) : null);
}
