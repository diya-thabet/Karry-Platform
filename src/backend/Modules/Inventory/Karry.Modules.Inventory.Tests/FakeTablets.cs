using System.Collections.Concurrent;
using System.Security.Cryptography;
using Karry.BuildingBlocks.Devices;
using Karry.Modules.Identity.Contracts;
using Karry.Testing;

namespace Karry.Modules.Inventory.Tests;

/// <summary>The store tablets the tests enrolled, who may not sign on them, and whose portal account is whose.</summary>
public sealed class FakeTablets : IDeviceDirectory, IFieldSigners, IReviewers
{
    private readonly ConcurrentDictionary<Guid, DeviceKey> keys = new();
    private readonly ConcurrentDictionary<Guid, bool> refused = new();
    private readonly ConcurrentDictionary<string, Guid> accounts = new();

    public void Add(TestTablet tablet)
    {
        ArgumentNullException.ThrowIfNull(tablet);
        var (x, y) = tablet.PublicKey;
        keys[tablet.Id] = new DeviceKey(tablet.Id, tablet.Site, new ECPoint { X = x, Y = y }, Revoked: false);
    }

    public void TurnAway(Guid person) => refused[person] = true;

    public void Link(string subject, Guid person) => accounts[subject] = person;

    public Task<DeviceKey?> FindAsync(Guid deviceId, CancellationToken cancellationToken) => Task.FromResult(keys.GetValueOrDefault(deviceId));

    public Task<bool> RememberAssertionAsync(Guid deviceId, string assertionId, DateTimeOffset expiresAt, CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<FieldSignerRefusal?> RefusalAsync(Guid userId, Guid siteId, CancellationToken cancellationToken) =>
        Task.FromResult(refused.ContainsKey(userId) ? new FieldSignerRefusal(FieldSignerRefusals.Deactivated) : null);

    public Task<Guid?> FieldAccountOfAsync(string subject, CancellationToken cancellationToken) =>
        Task.FromResult(accounts.TryGetValue(subject, out var person) ? person : (Guid?)null);
}
