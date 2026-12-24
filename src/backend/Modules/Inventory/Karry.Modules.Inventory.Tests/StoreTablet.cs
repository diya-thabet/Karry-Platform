using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Inventory.Application;
using Karry.Modules.Trust.Contracts;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Inventory.Tests;

/// <summary>A store tablet as the app is: an issue signed by two people, or a delivery signed by one, goes in a sync command, handled in the upload's transaction as the Sync module does.</summary>
public sealed class StoreTablet
{
    private static long sequence;
    private readonly InventoryHost host;
    private readonly StoreDriver store;
    private readonly TestTablet device;

    public StoreTablet(InventoryHost host, StoreDriver store, Guid? site = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(store);
        (this.host, this.store) = (host, store);
        device = TestTablet.Enrolled(host.Client, () => DateTimeOffset.UtcNow, store.Company, site ?? store.Site);
        host.Tablets.Add(device);
        Issuer = host.Users.Add("Sami Magasinier");
        Receiver = host.Users.Add("Mourad Mécano");
    }

    public Guid Issuer { get; }

    public Guid Receiver { get; set; }

    public JsonObject Issue(params JsonObject[] lines) => new()
    {
        ["issueId"] = Guid.CreateVersion7().ToString(),
        ["warehouseId"] = store.Store.ToString(),
        ["workOrderId"] = store.Order.ToString(),
        ["lines"] = new JsonArray([.. lines]),
        ["at"] = Now(),
    };

    /// <summary>Goods the storekeeper signs for: no price anywhere.</summary>
    public JsonObject Delivery(params JsonObject[] lines) => new()
    {
        ["deliveryId"] = Guid.CreateVersion7().ToString(),
        ["warehouseId"] = store.Store.ToString(),
        ["supplier"] = "Comptoir du Sud",
        ["reference"] = "BL-77",
        ["lines"] = new JsonArray([.. lines]),
        ["at"] = Now(),
    };

    public static JsonObject Line(Guid item, decimal quantity, params string[] serials)
    {
        var line = new JsonObject { ["itemId"] = item.ToString(), ["quantity"] = quantity };
        if (serials.Length > 0)
        {
            line["serials"] = new JsonArray([.. serials.Select(serial => (JsonNode)serial)]);
        }

        return line;
    }

    public JsonObject PayloadOf(JsonObject record)
    {
        var (first, second) = (Envelope(record, Issuer), Envelope(record, Receiver));
        return new JsonObject
        {
            ["record"] = record.DeepClone(),
            ["envelope"] = first,
            ["deviceSignature"] = device.SignEnvelope(first),
            ["coSignature"] = new JsonObject { ["envelope"] = second, ["deviceSignature"] = device.SignEnvelope(second) },
        };
    }

    /// <summary>The payload of a record one person signs.</summary>
    public JsonObject SinglePayloadOf(JsonObject record)
    {
        var envelope = Envelope(record, Issuer);
        return new JsonObject { ["record"] = record.DeepClone(), ["envelope"] = envelope, ["deviceSignature"] = device.SignEnvelope(envelope) };
    }

    public Task<HandlerOutcome> DeliverAsync(JsonObject record) => UploadAsync(SinglePayloadOf(record));

    public Task<HandlerOutcome> SendAsync(JsonObject record) => UploadAsync(PayloadOf(record));

    public async Task<HandlerOutcome> UploadAsync(JsonObject payload) => (await BatchAsync(payload)).Single();

    /// <summary>One upload with these commands, each behind its savepoint; a rejected one is rolled back to it.</summary>
    public async Task<IReadOnlyList<HandlerOutcome>> BatchAsync(params JsonObject[] payloads)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(host.Database.App);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var outcomes = new List<HandlerOutcome>();
        foreach (var payload in payloads)
        {
            await transaction.SaveAsync("command", ct);
            var outcome = await HandledAsync(payload, new Joined(connection, transaction));
            if (outcome is HandlerOutcome.Rejected)
            {
                await transaction.RollbackAsync("command", ct);
            }

            outcomes.Add(outcome);
        }

        await transaction.CommitAsync(ct);
        return outcomes;
    }

    private async Task<HandlerOutcome> HandledAsync(JsonObject payload, Joined transaction)
    {
        // A scope per command, as the Sync module has.
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(store.Company));
        ISyncCommandHandler handler = IsDelivery(payload["record"])
            ? scope.ServiceProvider.GetRequiredService<RecordSignedDelivery>()
            : scope.ServiceProvider.GetRequiredService<RecordSignedIssue>();
        using var document = JsonDocument.Parse(payload.ToJsonString());
        var now = DateTimeOffset.UtcNow;
        var command = new VerifiedCommand(
            Guid.CreateVersion7(), device.Id, device.Site, Interlocked.Increment(ref sequence), handler.Type, document.RootElement.Clone(), now, now, 0, payload.ToJsonString());
        return await handler.HandleAsync(command, transaction, TestContext.Current.CancellationToken);
    }

    private static bool IsDelivery(JsonNode? record) => record is JsonObject json && json.ContainsKey("deliveryId");

    private JsonObject Envelope(JsonObject record, Guid signer)
    {
        using var document = JsonDocument.Parse(record.ToJsonString());
        return new JsonObject
        {
            ["v"] = 1,
            ["envelopeId"] = Guid.CreateVersion7().ToString(),
            ["recordType"] = IsDelivery(record) ? SignedDeliveryRecord.Type : SignedIssueRecord.Type,
            ["recordId"] = (record["deliveryId"] ?? record["issueId"])!.GetValue<string>(),
            ["recordVersion"] = 1,
            ["payloadHash"] = SignatureEnvelopes.PayloadHash(document.RootElement),
            ["signer"] = new JsonObject { ["userId"] = signer.ToString(), ["role"] = "storekeeper", ["deviceId"] = device.Id.ToString() },
            ["context"] = new JsonObject { ["deviceTime"] = Now(), ["appVersion"] = "1.0.0" },
        };
    }

    private static string Now() => DateTimeOffset.UtcNow.AddMinutes(-5).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private sealed record Joined(DbConnection Connection, DbTransaction Transaction) : ISyncTransaction;
}
