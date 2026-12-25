using System.Collections.Concurrent;
using System.Data.Common;
using System.Security.Cryptography;
using Karry.BuildingBlocks.Devices;
using Karry.BuildingBlocks.Entitlements;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Notifications.Contracts;
using Karry.SharedKernel.Results;
using Karry.Testing;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>Plan limits are Billing's concern: here sites can always be created.</summary>
internal sealed class NoLimits : ILimitGuard
{
    public Task<Error?> CheckCreateAsync(string metric, int count, CancellationToken cancellationToken) =>
        Task.FromResult<Error?>(null);
}

/// <summary>The desks the tests enrolled, each with its public key; every assertion ID is accepted once.</summary>
public sealed class TestDevices : IDeviceDirectory
{
    private readonly ConcurrentDictionary<Guid, DeviceKey> keys = new();
    private readonly ConcurrentDictionary<string, bool> seen = new();

    public void Add(TestTablet desk)
    {
        ArgumentNullException.ThrowIfNull(desk);
        var (x, y) = desk.PublicKey;
        keys[desk.Id] = new DeviceKey(desk.Id, desk.Site, new ECPoint { X = x, Y = y }, Revoked: false);
    }

    public Task<DeviceKey?> FindAsync(Guid deviceId, CancellationToken cancellationToken) =>
        Task.FromResult(keys.GetValueOrDefault(deviceId));

    public Task<bool> RememberAssertionAsync(Guid deviceId, string assertionId, DateTimeOffset expiresAt, CancellationToken cancellationToken) =>
        Task.FromResult(seen.TryAdd($"{deviceId:N}:{assertionId}", true));
}

/// <summary>Everyone may sign on every site, except the people turned away (deactivated, say).</summary>
public sealed class TestSigners : IFieldSigners
{
    private readonly ConcurrentDictionary<Guid, bool> refused = new();

    public void TurnAway(Guid person) => refused[person] = true;

    public Task<FieldSignerRefusal?> RefusalAsync(Guid userId, Guid siteId, CancellationToken cancellationToken) =>
        Task.FromResult(refused.ContainsKey(userId) ? new FieldSignerRefusal(FieldSignerRefusals.Deactivated, DateTimeOffset.UtcNow) : null);
}

internal sealed class LinkedReviewers(ConcurrentDictionary<string, Guid> links) : IReviewers
{
    public Task<Guid?> FieldAccountOfAsync(string subject, CancellationToken cancellationToken) =>
        Task.FromResult(links.TryGetValue(subject, out var field) ? field : (Guid?)null);
}

internal sealed class NoParticipants : IFlagParticipants
{
    public Task<bool> TookPartAsync(Guid person, IReadOnlyList<FlagSubject> related, CancellationToken cancellationToken) => Task.FromResult(false);
}

internal sealed class NoNotices : INotices
{
    public Task PublishAsync(DbConnection connection, DbTransaction transaction, Notice notice, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}

/// <summary>The tests' weighmasters are no user of Identity: flags name nobody.</summary>
internal sealed class NoUserNames : IUserNames
{
    public Task<IReadOnlyDictionary<string, string>> BySubjectAsync(IReadOnlyCollection<string> subjects, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());

    public Task<IReadOnlyDictionary<Guid, string>> ByIdAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
}
