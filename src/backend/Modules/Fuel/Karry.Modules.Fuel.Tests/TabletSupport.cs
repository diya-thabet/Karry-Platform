using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Devices;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Trust.Contracts;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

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
        keys[tablet.Id] = new DeviceKey(tablet.Id, tablet.Site, x, y, Revoked: false);
    }

    public Task<DeviceKey?> FindAsync(Guid deviceId, CancellationToken cancellationToken) => Task.FromResult(keys.GetValueOrDefault(deviceId));

    public Task<bool> RememberAssertionAsync(Guid deviceId, string assertionId, DateTimeOffset expiresAt, CancellationToken cancellationToken) =>
        Task.FromResult(seen.TryAdd($"{deviceId:N}:{assertionId}", true));
}

/// <summary>Everyone may sign on every site, except the people a test turns away (deactivated, say).</summary>
public sealed class TestSigners : IFieldSigners
{
    private readonly ConcurrentDictionary<Guid, bool> refused = new();

    public void TurnAway(Guid person) => refused[person] = true;

    public Task<FieldSignerRefusal?> RefusalAsync(Guid userId, Guid siteId, CancellationToken cancellationToken) =>
        Task.FromResult(refused.ContainsKey(userId) ? new FieldSignerRefusal(FieldSignerRefusals.Deactivated, DateTimeOffset.UtcNow) : null);
}

/// <summary>
/// An attendant's tablet as the field app is: a signed record goes in a sync command, and the server handles it as the
/// Sync module does, in the tenant, joined to the upload's transaction and rolled back when rejected.
/// </summary>
internal sealed class Tablet(FuelHost host, TestTablet device, Guid tenant)
{
    private static long sequence;

    public Guid Signer { get; } = Guid.CreateVersion7();

    public Guid Site => device.Site;

    /// <summary>A record in the envelope v1 the attendant signs (the photos' capture records beside it).</summary>
    public JsonObject Signed(JsonObject record, string type, string idMember, Guid? signer = null)
    {
        using var document = JsonDocument.Parse(record.ToJsonString());
        var envelope = new JsonObject
        {
            ["v"] = 1,
            ["envelopeId"] = Guid.CreateVersion7().ToString(),
            ["recordType"] = type,
            ["recordId"] = record[idMember]!.GetValue<string>(),
            ["recordVersion"] = 1,
            ["payloadHash"] = SignatureEnvelopes.PayloadHash(document.RootElement),
            ["signer"] = new JsonObject { ["userId"] = (signer ?? Signer).ToString(), ["role"] = "fuel-attendant", ["deviceId"] = device.Id.ToString() },
            ["context"] = new JsonObject { ["deviceTime"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture), ["appVersion"] = "1.0.0" },
        };
        var signed = new JsonObject { ["record"] = record.DeepClone(), ["envelope"] = envelope, ["deviceSignature"] = device.SignEnvelope(envelope) };
        signed["captures"] = new JsonArray([.. record.Select(m => m.Value?.GetValueKind() == JsonValueKind.String ? m.Value.GetValue<string>() : null)
            .OfType<string>().Where(v => v.StartsWith("sha256:", StringComparison.Ordinal))
            .Select(v => (JsonNode)new JsonObject { ["sha256"] = v["sha256:".Length..] })]);
        return signed;
    }

    public async Task<HandlerOutcome> SendAsync(string type, JsonObject payload)
    {
        using var document = JsonDocument.Parse(payload.ToJsonString());
        await using var connection = new NpgsqlConnection(host.Database.App);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        var handler = (ISyncCommandHandler)scope.ServiceProvider.GetRequiredService(scope.ServiceProvider.GetRequiredService<SyncCommandTypes>().HandlerOf(type)!);
        var now = DateTimeOffset.UtcNow;
        var command = new VerifiedCommand(
            Guid.CreateVersion7(), device.Id, device.Site, Interlocked.Increment(ref sequence), type, document.RootElement.Clone(), now, now, 0, payload.ToJsonString());

        var outcome = await handler.HandleAsync(command, new Joined(connection, transaction), TestContext.Current.CancellationToken);
        await (outcome is HandlerOutcome.Rejected ? transaction.RollbackAsync(TestContext.Current.CancellationToken) : transaction.CommitAsync(TestContext.Current.CancellationToken));
        return outcome;
    }

    private sealed record Joined(System.Data.Common.DbConnection Connection, System.Data.Common.DbTransaction Transaction) : ISyncTransaction;
}
