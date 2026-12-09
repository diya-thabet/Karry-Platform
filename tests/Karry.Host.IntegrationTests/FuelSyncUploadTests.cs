using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.Modules.Trust.Contracts;
using Karry.Testing;

namespace Karry.Host.IntegrationTests;

/// <summary>
/// P3.9 "done when" on the real upload path: the four signed fuel commands (a dip, a delivery, a co-signed refuel, an
/// other use) go through <c>POST /sync/batches</c> in one batch, each handled in the upload's transaction by the real
/// host (Sync, Trust, Fuel, Assets, Identity together), and the portal reads them back. Handlers run in the Host, not in
/// the Workers, so the Host is where a missing registration would show.
/// </summary>
[Trait("Story", "US-P3-FUEL-03")]
public sealed class FuelSyncUploadTests(SyncHost host) : IClassFixture<SyncHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-015")]
    public async Task The_four_signed_fuel_commands_go_through_one_upload_and_the_portal_reads_them()
    {
        var company = await host.CompanyAsync("fuel");
        var admin = host.Admin(company);
        var storage = await StorageWithTableAsync(admin, company.North);
        using var tablet = await host.TabletAsync(company);
        host.Clock.Advance(TimeSpan.FromMinutes(30));
        var at = host.Clock.GetUtcNow().AddMinutes(-2);
        var commands = new[]
        {
            Command(tablet, 1, "fuel.dip.record.v1", Signed(tablet, "fuel.dip", "dipId", Dip(storage, at), company.Operator)),
            Command(tablet, 2, "fuel.delivery.record.v1", Signed(tablet, "fuel.delivery", "deliveryId", Delivery(storage, at), company.Operator)),
            Command(tablet, 3, "fuel.dispense.record.v1", CoSigned(tablet, Dispense(storage, company.Excavator, at), company.Operator, company.Roaming)),
            Command(tablet, 4, "fuel.other_use.record.v1", Signed(tablet, "fuel.other_use", "otherUseId", OtherUse(storage, at), company.Operator)),
        };

        var upload = await ReadAsync(await tablet.SendAsync(HttpMethod.Post, "/api/v1/sync/batches", new { commands }), HttpStatusCode.OK);

        var statuses = upload.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("status").GetString()).ToList();
        statuses.Should().HaveCount(4).And.NotContain("rejected", upload.ToString());
        foreach (var (collection, marker) in new[] { ("dips", "dipCm"), ("deliveries", "deliveredLitres"), ("dispenses", "totalizerAfter"), ("other-uses", "counterparty") })
        {
            var read = await ReadAsync(await host.SendAsync(HttpMethod.Get, $"/api/v1/fuel/storages/{storage}/{collection}", admin), HttpStatusCode.OK);
            read.GetProperty("items").EnumerateArray().Should().ContainSingle(collection).Which.TryGetProperty(marker, out _).Should().BeTrue(collection);
        }

        var again = await ReadAsync(await tablet.SendAsync(HttpMethod.Post, "/api/v1/sync/batches", new { commands }), HttpStatusCode.OK);
        again.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("status").GetString()).Should().OnlyContain(s => s == "duplicate");
    }

    private async Task<Guid> StorageWithTableAsync(string admin, Guid site)
    {
        var created = await ReadAsync(await host.SendAsync(HttpMethod.Post, "/api/v1/fuel/storages", admin,
            new { siteId = site, code = "T-01", kind = "tank", product = "diesel", name = "Cuve", capacityLitres = 10_000m }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        var table = new { effectiveFrom = "2026-01-02", csv = "0;0\n100;10000" };
        await ReadAsync(await host.SendAsync(HttpMethod.Post, $"/api/v1/fuel/storages/{id}/calibrations", admin, table), HttpStatusCode.Created);
        return id;
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(expected, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static string Instant(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static string Photo(char c) => "sha256:" + new string(c, 64);

    private static JsonObject Dip(Guid storage, DateTimeOffset at) => new()
    {
        ["dipId"] = Guid.CreateVersion7().ToString(),
        ["storageId"] = storage.ToString(),
        ["dipMm"] = 425,
        ["at"] = Instant(at),
        ["photo"] = Photo('c'),
    };

    private static JsonObject Delivery(Guid storage, DateTimeOffset at) => new()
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

    private static JsonObject Dispense(Guid storage, Guid machine, DateTimeOffset at) => new()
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

    private static JsonObject OtherUse(Guid storage, DateTimeOffset at) => new()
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

    private static JsonObject Envelope(TestTablet tablet, JsonObject record, string type, string idMember, Guid signer)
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
            ["evidence"] = new JsonArray([.. record.Select(m => m.Value?.GetValueKind() == JsonValueKind.String ? m.Value.GetValue<string>() : null).OfType<string>()
                .Where(v => v.StartsWith("sha256:", StringComparison.Ordinal)).Distinct().Select(v => (JsonNode)JsonValue.Create(v)!)]),
            ["signer"] = new JsonObject { ["userId"] = signer.ToString(), ["role"] = "operator", ["deviceId"] = tablet.Id.ToString() },
            ["context"] = new JsonObject { ["deviceTime"] = "2026-12-09T10:02:11.250+00:00", ["appVersion"] = "1.4.0" },
        };
    }

    /// <summary>The record, its envelope signed by the attendant on this tablet, and the capture records of its photos (as the camera writes them).</summary>
    private static JsonObject Signed(TestTablet tablet, string type, string idMember, JsonObject record, Guid signer)
    {
        var envelope = Envelope(tablet, record, type, idMember, signer);
        return new JsonObject { ["record"] = record, ["envelope"] = envelope, ["deviceSignature"] = tablet.SignEnvelope(envelope), ["captures"] = CapturesOf(record) };
    }

    /// <summary>A refuel as the tablet sends it (ADR-0052): signed by the attendant, and again by the receiver in <c>coSignature</c>.</summary>
    private static JsonObject CoSigned(TestTablet tablet, JsonObject record, Guid attendant, Guid receiver)
    {
        var payload = Signed(tablet, "fuel.dispense", "dispenseId", record, attendant);
        var second = Envelope(tablet, record, "fuel.dispense", "dispenseId", receiver);
        payload["coSignature"] = new JsonObject { ["envelope"] = second, ["deviceSignature"] = tablet.SignEnvelope(second) };
        return payload;
    }

    private static JsonArray CapturesOf(JsonObject record) =>
        [.. record.Select(m => m.Value?.GetValueKind() == JsonValueKind.String ? m.Value.GetValue<string>() : null).OfType<string>()
            .Where(v => v.StartsWith("sha256:", StringComparison.Ordinal)).Select(v => (JsonNode)new JsonObject { ["sha256"] = v["sha256:".Length..] })];

    private static JsonObject Command(TestTablet tablet, long sequence, string type, JsonObject payload) => tablet.Command(sequence, payload, type: type);
}
