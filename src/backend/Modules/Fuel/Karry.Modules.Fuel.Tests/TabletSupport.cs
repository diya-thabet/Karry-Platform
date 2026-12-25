using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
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
        keys[tablet.Id] = new DeviceKey(tablet.Id, tablet.Site, new ECPoint { X = x, Y = y }, Revoked: false);
    }

    public Task<DeviceKey?> FindAsync(Guid deviceId, CancellationToken cancellationToken) => Task.FromResult(keys.GetValueOrDefault(deviceId));

    public Task<bool> RememberAssertionAsync(Guid deviceId, string assertionId, DateTimeOffset expiresAt, CancellationToken cancellationToken) =>
        Task.FromResult(seen.TryAdd($"{deviceId:N}:{assertionId}", true));
}

/// <summary>The machines the tests registered (no Assets module here): each with the site it stands on and its tank.</summary>
public sealed class TestAssets : Karry.Modules.Assets.Contracts.IAssetDirectory
{
    private readonly ConcurrentDictionary<Guid, Karry.Modules.Assets.Contracts.AssetSummary> machines = new();

    public Guid Add(Guid site, decimal? tankLitres)
    {
        var id = Guid.CreateVersion7();
        machines[id] = new Karry.Modules.Assets.Contracts.AssetSummary(id, "PEL-01", "excavator") { Sites = [new Karry.Modules.Assets.Contracts.AssetSiteAssignment(site, DateTimeOffset.UtcNow.AddYears(-1))], FuelTankLitres = tankLitres };
        return id;
    }

    public Task<Karry.Modules.Assets.Contracts.AssetSummary?> FindAsync(Guid assetId, CancellationToken cancellationToken) => Task.FromResult(machines.GetValueOrDefault(assetId));
}

/// <summary>Office accounts linked to a field account (Identity's answer for separation of duties), by subject.</summary>
public sealed class TestReviewers : Karry.Modules.Identity.Contracts.IReviewers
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

/// <summary>
/// An attendant's tablet as the field app is: a signed record goes in a sync command, and the server handles it as the
/// Sync module does, in the tenant, joined to the upload's transaction and rolled back when rejected.
/// </summary>
internal sealed class Tablet(FuelHost host, TestTablet device, Guid tenant)
{
    private static long sequence;

    public Guid Signer { get; } = Guid.CreateVersion7();

    public Guid Site => device.Site;

    /// <summary>The record signed again by the person who received the fuel, on the same tablet (ADR-0052): the command's <c>coSignature</c>.</summary>
    public JsonObject CoSigned(JsonObject record, string type, string idMember, Guid receiver)
    {
        var signed = Signed(record, type, idMember);
        var second = EnvelopeOf(record, type, idMember, receiver);
        signed["coSignature"] = new JsonObject { ["envelope"] = second, ["deviceSignature"] = device.SignEnvelope(second) };
        return signed;
    }

    private JsonObject EnvelopeOf(JsonObject record, string type, string idMember, Guid signer)
    {
        using var document = JsonDocument.Parse(record.ToJsonString());
        return new JsonObject
        {
            ["v"] = 1,
            ["envelopeId"] = Guid.CreateVersion7().ToString(),
            ["recordType"] = type,
            ["recordId"] = record[idMember]!.GetValue<string>(),
            ["recordVersion"] = 1,
            ["payloadHash"] = SignatureEnvelopes.PayloadHash(document.RootElement),
            ["signer"] = new JsonObject { ["userId"] = signer.ToString(), ["role"] = "fuel-attendant", ["deviceId"] = device.Id.ToString() },
            ["context"] = new JsonObject { ["deviceTime"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture), ["appVersion"] = "1.0.0" },
        };
    }

    /// <summary>A record in the envelope v1 the attendant signs (the photos' capture records beside it).</summary>
    public JsonObject Signed(JsonObject record, string type, string idMember, Guid? signer = null)
    {
        var envelope = EnvelopeOf(record, type, idMember, signer ?? Signer);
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

/// <summary>The integrity flags a fuel test host keeps instead of the Integrity module: every rule on with its default, each flag raised remembered.</summary>
public sealed class TestIntegrity : Karry.Modules.Integrity.Contracts.IIntegrityFlags
{
    private readonly ConcurrentQueue<(Karry.Modules.Integrity.Contracts.FlagSubject Subject, string Rule, Karry.Modules.Integrity.Contracts.Finding Finding)> raised = new();

    /// <summary>The catalogue's defaults of the rules the Fuel handlers read.</summary>
    private static readonly Dictionary<string, IReadOnlyDictionary<string, decimal>> Defaults = new(StringComparer.Ordinal)
    {
        ["RULE-FUEL-01"] = new Dictionary<string, decimal> { ["variancePercent"] = 1m },
        ["RULE-FUEL-02"] = new Dictionary<string, decimal> { ["marginPercent"] = 5m },
        ["RULE-FUEL-03"] = new Dictionary<string, decimal> { ["meterTolerance"] = 0.5m },
        ["RULE-FUEL-04"] = new Dictionary<string, decimal> { ["varianceTolerancePercent"] = 0.5m },
        ["RULE-FUEL-05"] = new Dictionary<string, decimal> { ["deviationPercent"] = 18m, ["estimatedDeviationPercent"] = 30m, ["robustZ"] = 3.5m, ["minIntervals"] = 8m },
        ["RULE-FUEL-06"] = new Dictionary<string, decimal> { ["minUsage"] = 0.5m },
        ["RULE-FUEL-07"] = new Dictionary<string, decimal> { ["hoursMarginMinutes"] = 30m },
        ["RULE-FUEL-08"] = new Dictionary<string, decimal> { ["minRefuels"] = 3m, ["smallPercent"] = 25m, ["windowHours"] = 12m },
    };

    private readonly ConcurrentDictionary<string, Karry.Modules.Integrity.Contracts.RuleSettings> settings = new(StringComparer.Ordinal);

    public IReadOnlyList<(Karry.Modules.Integrity.Contracts.FlagSubject Subject, string Rule, Karry.Modules.Integrity.Contracts.Finding Finding)> Raised => [.. raised];

    public void Set(string rule, bool enabled, IReadOnlyDictionary<string, decimal> thresholds) =>
        settings[rule] = new Karry.Modules.Integrity.Contracts.RuleSettings(rule, enabled, thresholds);

    public Task<Karry.Modules.Integrity.Contracts.RuleSettings> SettingsAsync(string rule, CancellationToken cancellationToken)
    {
        return Task.FromResult(settings.GetValueOrDefault(rule) ?? new Karry.Modules.Integrity.Contracts.RuleSettings(rule, true, Defaults.GetValueOrDefault(rule) ?? new Dictionary<string, decimal>()));
    }

    public Task SyncAsync(
        System.Data.Common.DbConnection connection, System.Data.Common.DbTransaction transaction, Karry.Modules.Integrity.Contracts.FlagSubject subject, string rule,
        Guid? siteId, IReadOnlyList<Karry.Modules.Integrity.Contracts.Finding> findings, CancellationToken cancellationToken)
    {
        foreach (var finding in findings)
        {
            raised.Enqueue((subject, rule, finding));
        }

        return Task.CompletedTask;
    }
}

/// <summary>What the site's shift calendar says in a fuel test: working unless a test says it is not (nothing says: the rule judges nothing).</summary>
public sealed class TestSiteHours : Karry.Modules.Organization.Contracts.ISiteHours
{
    private bool? answer = true;

    public void Say(bool? open) => answer = open;

    public Task<bool?> OpenAtAsync(Guid siteId, DateTimeOffset instant, TimeSpan margin, CancellationToken cancellationToken) => Task.FromResult(answer);
}

/// <summary>What the shift entries say around a refuel in a fuel test: nothing known unless a test sets the bracket.</summary>
public sealed class TestShiftReadings : Karry.Modules.FieldOps.Contracts.IShiftMeterReadings
{
    private Karry.Modules.FieldOps.Contracts.MeterBracket bracket = new(null, null);

    public void Say(Karry.Modules.FieldOps.Contracts.MeterReadingPoint? before, Karry.Modules.FieldOps.Contracts.MeterReadingPoint? after) => bracket = new(before, after);

    public Task<Karry.Modules.FieldOps.Contracts.MeterBracket> AroundAsync(Guid assetId, string meterKind, DateTimeOffset instant, CancellationToken cancellationToken) => Task.FromResult(bracket);
}

/// <summary>Every meter a fuel test names is an hour meter in working order.</summary>
public sealed class TestMeters : Karry.Modules.Assets.Contracts.IMeterDirectory
{
    public Task<Karry.Modules.Assets.Contracts.MeterSummary?> FindAsync(Guid meterId, CancellationToken cancellationToken) =>
        Task.FromResult<Karry.Modules.Assets.Contracts.MeterSummary?>(new(meterId, Guid.Empty, "TEST", "hours", "ok", []));
}

/// <summary>No meter of the test yard ever failed.</summary>
public sealed class TestMeterEvents : Karry.Modules.Assets.Contracts.IMeterEvents
{
    public Task<IReadOnlyList<Karry.Modules.Assets.Contracts.MeterEventSummary>> OfMeterAsync(Guid meterId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Karry.Modules.Assets.Contracts.MeterEventSummary>>([]);
}
