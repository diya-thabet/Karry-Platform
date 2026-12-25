using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Trust.Contracts;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Fuel.Tests;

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
