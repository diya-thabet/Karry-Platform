using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.Modules.Documents.Application;
using Karry.Modules.Documents.Domain;
using Karry.Modules.Documents.Infrastructure;
using Karry.Modules.Trust.Contracts;
using Karry.Testing;

namespace Karry.Host.IntegrationTests;

/// <summary>
/// P3.4 "done when" (ADR-0044): a ticket goes from the desk's signed command, through the whole sync pipeline, to a
/// printed PDF whose QR verifies on the public page, in the real host (Sync, Trust, Weighbridge, Sales, Materials,
/// Verification, Documents, Identity together).
/// </summary>
[Trait("Story", "US-P3-WB-01")]
public sealed class TicketSyncTests(SyncHost host) : IClassFixture<SyncHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("TestCase", "TC-P3-WB-001")]
    public async Task A_signed_ticket_goes_through_sync_into_review_and_prints_a_pdf_whose_qr_verifies()
    {
        var company = await host.CompanyAsync("ticket");
        var sale = await SaleAsync(company);
        using var desk = await host.TabletAsync(company);
        var block = await ReadAsync(await desk.SendAsync(HttpMethod.Post, "/api/v1/weighbridge/number-blocks", new { size = 5 }), HttpStatusCode.Created);
        host.Clock.Advance(TimeSpan.FromMinutes(30));
        var record = Record(sale, block.GetProperty("first").GetInt64(), host.Clock.GetUtcNow());

        var upload = await ReadAsync(await desk.SendAsync(HttpMethod.Post, "/api/v1/sync/batches", new { commands = new[] { Command(desk, record, company.Operator) } }), HttpStatusCode.OK);

        upload.GetProperty("results")[0].GetProperty("status").GetString().Should().Be("accepted", upload.ToString());
        var ticketId = record["ticketId"]!.GetValue<string>();
        var ticket = await ReadAsync(await host.SendAsync(HttpMethod.Get, $"/api/v1/weighbridge/tickets/{ticketId}", host.Admin(company)), HttpStatusCode.OK);
        (ticket.GetProperty("netKg").GetDecimal(), ticket.GetProperty("amount").GetDecimal()).Should().Be((26_480m, 794.4m), "26.48 t × 30 TND");
        var review = await ReadAsync(await host.SendAsync(HttpMethod.Get, "/api/v1/verification/items?status=all", host.Admin(company)), HttpStatusCode.OK);
        review.GetProperty("items").EnumerateArray().Select(i => (i.GetProperty("recordType").GetString(), i.GetProperty("recordId").GetString()))
            .Should().ContainSingle().Which.Should().Be(("weighbridge.scale_ticket", ticketId));

        using var printed = await host.Client.SendAsync(Print(company, ticketId), Ct);
        printed.StatusCode.Should().Be(HttpStatusCode.OK, await printed.Content.ReadAsStringAsync(Ct));
        var pdf = await printed.Content.ReadAsByteArrayAsync(Ct);
        var envelope = printed.Headers.GetValues("X-Karry-Envelope").Single();
        var address = host.TicketPrints.Addresses.Single(a => a.AbsolutePath.EndsWith(envelope, StringComparison.Ordinal));
        var pdfHash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(pdf));
        using var check = await host.Client.PostAsJsonAsync($"/api/v1/documents/verify/{envelope}", new { token = address.Fragment.TrimStart('#'), pdfHash }, Ct);
        var verified = await ReadAsync(check, HttpStatusCode.OK);
        (verified.GetProperty("type").GetString(), verified.GetProperty("reference").GetString(), verified.GetProperty("pdfMatches").GetBoolean())
            .Should().Be(("scale_ticket", block.GetProperty("first").GetInt64().ToString(CultureInfo.InvariantCulture), true));
    }

    /// <summary>What a ticket sells: a truck, a customer, a product of the company's material, its price on the North site from today.</summary>
    private sealed record Sale(Guid Truck, Guid Customer, Guid Product);

    private async Task<Sale> SaleAsync(Company company)
    {
        var admin = host.Admin(company);
        var today = DateOnly.FromDateTime(host.Clock.GetUtcNow().UtcDateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var sale = new Sale(
            await CreatedAsync(admin, "/api/v1/weighbridge/trucks", new { plate = "123 TU 4567", tare = new { kg = 14_250m, on = today, method = "weighed" } }),
            await CreatedAsync(admin, "/api/v1/sales/customers", new { code = "CLI-1", legalName = "Bâtisseurs du Cap", basis = "t" }),
            await CreatedAsync(admin, "/api/v1/sales/products", new { code = "G-0/31", name = "Grave 0/31.5", materialId = company.Material, saleUnit = "t" }));
        var prices = new { siteId = company.North, currency = "tnd", effectiveFrom = today, lines = new[] { new { productId = sale.Product, unitPrice = 30m } } };
        await CreatedAsync(admin, "/api/v1/sales/price-lists", prices);
        return sale;
    }

    private async Task<Guid> CreatedAsync(string token, string path, object body) =>
        (await ReadAsync(await host.SendAsync(HttpMethod.Post, path, token, body), HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(expected, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>An outbound ticket weighed in the last half hour: tare 14 250 kg, gross 40 730 kg.</summary>
    private static JsonObject Record(Sale sale, long number, DateTimeOffset now) => new()
    {
        ["ticketId"] = Guid.CreateVersion7().ToString(),
        ["number"] = number,
        ["direction"] = "outbound",
        ["truckId"] = sale.Truck.ToString(),
        ["driver"] = "Karim",
        ["customerId"] = sale.Customer.ToString(),
        ["productId"] = sale.Product.ToString(),
        ["firstPass"] = Pass(14_250, now.AddMinutes(-25)),
        ["secondPass"] = Pass(40_730, now.AddMinutes(-5)),
    };

    private static JsonObject Pass(long kg, DateTimeOffset at) => new()
    {
        ["kg"] = kg,
        ["at"] = at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
        ["source"] = "manual",
        ["photo"] = "sha256:" + new string('a', 64),
    };

    /// <summary>The ticket command as the desk sends it: the record, its envelope signed by the weighmaster on this desk.</summary>
    private static JsonObject Command(TestTablet desk, JsonObject record, Guid weighmaster)
    {
        using var recordDocument = JsonDocument.Parse(record.ToJsonString());
        var envelope = new JsonObject
        {
            ["v"] = 1,
            ["envelopeId"] = Guid.CreateVersion7().ToString(),
            ["recordType"] = "weighbridge.scale_ticket",
            ["recordId"] = record["ticketId"]!.GetValue<string>(),
            ["recordVersion"] = 1,
            ["payloadHash"] = SignatureEnvelopes.PayloadHash(recordDocument.RootElement),
            ["signer"] = new JsonObject { ["userId"] = weighmaster.ToString(), ["role"] = "weighmaster", ["deviceId"] = desk.Id.ToString() },
            ["context"] = new JsonObject { ["deviceTime"] = "2026-12-02T10:02:11.250+00:00", ["appVersion"] = "1.4.0" },
        };
        var payload = new JsonObject { ["record"] = record, ["envelope"] = envelope, ["deviceSignature"] = desk.SignEnvelope(envelope) };
        return desk.Command(1, payload, type: "weighbridge.ticket.issue.v1");
    }

    private HttpRequestMessage Print(Company company, string ticketId)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/documents/scale-tickets/{ticketId}?format=a5");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", host.Admin(company));
        return request;
    }
}

/// <summary>Renders scale tickets as the host does, and remembers each verification address (its token is in the QR only).</summary>
public sealed class RecordingTicketRenderer : IScaleTicketRenderer
{
    public ConcurrentQueue<Uri> Addresses { get; } = new();

    public byte[] Render(ScaleTicketContent content, Uri verification, TicketPrint print)
    {
        Addresses.Enqueue(verification);
        return ScaleTicketPdf.Render(content, verification, print);
    }
}
