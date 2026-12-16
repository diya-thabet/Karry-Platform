using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.Modules.Trust.Contracts;
using Karry.Testing;

namespace Karry.Host.IntegrationTests;

/// <summary>The signed fuel payloads a tablet sends, as the tablet builds them (shared by the upload and the security tests of P3.9).</summary>
internal static class FuelPayloads
{
    internal static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static async Task<Guid> StorageWithTableAsync(SyncHost host, string admin, Guid site)
    {
        var created = await ReadAsync(await host.SendAsync(HttpMethod.Post, "/api/v1/fuel/storages", admin,
            new { siteId = site, code = "T-01", kind = "tank", product = "diesel", name = "Cuve", capacityLitres = 10_000m }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        var table = new { effectiveFrom = "2026-01-02", csv = "0;0\n100;10000" };
        await ReadAsync(await host.SendAsync(HttpMethod.Post, $"/api/v1/fuel/storages/{id}/calibrations", admin, table), HttpStatusCode.Created);
        return id;
    }

    internal static async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(expected, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    internal static string Instant(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    internal static string Photo(char c) => "sha256:" + new string(c, 64);

    internal static JsonObject Dip(Guid storage, DateTimeOffset at) => new()
    {
        ["dipId"] = Guid.CreateVersion7().ToString(),
        ["storageId"] = storage.ToString(),
        ["dipMm"] = 425,
        ["at"] = Instant(at),
        ["photo"] = Photo('c'),
    };

    internal static JsonObject Delivery(Guid storage, DateTimeOffset at) => new()
    {
        ["deliveryId"] = Guid.CreateVersion7().ToString(),
        ["storageId"] = storage.ToString(),
        ["supplier"] = "Agil",
        ["noteNumber"] = "BL-1",
        ["orderedLitres"] = 5000,
        ["deliveredLitres"] = 4800,
        ["dipBeforeMm"] = 100,
        ["dipAfterMm"] = 579,
        ["at"] = Instant(at),
        ["notePhoto"] = Photo('d'),
    };

    internal static JsonObject Dispense(Guid storage, Guid machine, DateTimeOffset at) => new()
    {
        ["dispenseId"] = Guid.CreateVersion7().ToString(),
        ["storageId"] = storage.ToString(),
        ["assetId"] = machine.ToString(),
        ["litres"] = 120,
        ["totalizerBefore"] = 5000,
        ["totalizerAfter"] = 5120,
        ["at"] = Instant(at),
        ["totalizerBeforePhoto"] = Photo('1'),
        ["totalizerAfterPhoto"] = Photo('2'),
    };

    internal static JsonObject OtherUse(Guid storage, DateTimeOffset at) => new()
    {
        ["otherUseId"] = Guid.CreateVersion7().ToString(),
        ["storageId"] = storage.ToString(),
        ["kind"] = "generator",
        ["counterparty"] = "Groupe du chantier",
        ["litres"] = 40,
        ["reason"] = "Le groupe est tombé en panne sèche",
        ["totalizerBefore"] = 7000,
        ["totalizerAfter"] = 7040,
        ["at"] = Instant(at),
        ["photoBefore"] = Photo('4'),
        ["photoAfter"] = Photo('5'),
    };

    internal static JsonObject Envelope(TestTablet tablet, JsonObject record, string type, string idMember, Guid signer)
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
            ["evidence"] = new JsonArray([.. References(record).Distinct().Select(v => (JsonNode)JsonValue.Create(v)!)]),
            ["signer"] = new JsonObject { ["userId"] = signer.ToString(), ["role"] = "operator", ["deviceId"] = tablet.Id.ToString() },
            ["context"] = new JsonObject { ["deviceTime"] = "2026-12-09T10:02:11.250+00:00", ["appVersion"] = "1.4.0" },
        };
    }

    /// <summary>The record, its envelope signed by the attendant on this tablet, and the capture records of its photos (as the camera writes them).</summary>
    internal static JsonObject Signed(TestTablet tablet, string type, string idMember, JsonObject record, Guid signer)
    {
        var envelope = Envelope(tablet, record, type, idMember, signer);
        return new JsonObject { ["record"] = record, ["envelope"] = envelope, ["deviceSignature"] = tablet.SignEnvelope(envelope), ["captures"] = CapturesOf(record) };
    }

    /// <summary>A refuel as the tablet sends it (ADR-0052): signed by the attendant, and again by the receiver in <c>coSignature</c>.</summary>
    internal static JsonObject CoSigned(TestTablet tablet, JsonObject record, Guid attendant, Guid receiver)
    {
        var payload = Signed(tablet, "fuel.dispense", "dispenseId", record, attendant);
        var second = Envelope(tablet, record, "fuel.dispense", "dispenseId", receiver);
        payload["coSignature"] = new JsonObject { ["envelope"] = second, ["deviceSignature"] = tablet.SignEnvelope(second) };
        return payload;
    }

    internal static JsonArray CapturesOf(JsonObject record) =>
        [.. References(record).Select(v => (JsonNode)new JsonObject { ["sha256"] = v["sha256:".Length..] })];

    /// <summary>Every <c>sha256:</c> reference in the record, at any depth (a report's photos sit in a list).</summary>
    private static IEnumerable<string> References(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(m => References(m.Value)),
        JsonArray a => a.SelectMany(References),
        JsonValue v when v.GetValueKind() == JsonValueKind.String && v.GetValue<string>().StartsWith("sha256:", StringComparison.Ordinal) => [v.GetValue<string>()],
        _ => [],
    };

    internal static JsonObject Command(TestTablet tablet, long sequence, string type, JsonObject payload) => tablet.Command(sequence, payload, type: type);
}
