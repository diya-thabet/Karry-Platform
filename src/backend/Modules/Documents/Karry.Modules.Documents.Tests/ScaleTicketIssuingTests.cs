using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Karry.Modules.Documents.Api;
using Karry.Modules.Organization.Contracts;
using Karry.Testing;
using Npgsql;

namespace Karry.Modules.Documents.Tests;

/// <summary>
/// A scale ticket's PDF (ADR-0044, US-P3-WB-01 AC5, TC-P3-WB-001): issued on A5 or an 80 mm roll with an envelope whose
/// hashes and ticket are ledgered, and whose QR opens the public page, which names the ticket's number.
/// </summary>
[Trait("Story", "US-P3-WB-01")]
public sealed class ScaleTicketIssuingTests(DocumentsHost host) : IClassFixture<DocumentsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("TestCase", "TC-P3-WB-001")]
    public async Task A_ticket_is_printed_on_a5_with_an_envelope_ledgered_and_its_qr_verifies_on_the_public_page()
    {
        var tenant = await ProvisionAsync();
        var ticket = host.Tickets.Add(Site(), 4201);

        using var response = await PrintAsync(new Print(tenant, ticket.Id, "a5"));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        var envelope = Guid.Parse(response.Headers.GetValues(DocumentsModule.EnvelopeHeader).Single());
        var pdf = await response.Content.ReadAsByteArrayAsync(Ct);
        Encoding.Latin1.GetString(pdf).Should().StartWith("%PDF-").And.MatchRegex(@"/Subtype\s*/Image", "the QR is drawn");
        var pdfHash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(pdf));
        (await RowAsync($"SELECT type || '|' || subject_id || '|' || reference || '|' || pdf_hash FROM documents.envelopes WHERE id = '{envelope}'"))
            .Should().Be($"scale_ticket|{ticket.Id}|4201|{pdfHash}");
        var ledger = JsonDocument.Parse(await RowAsync(
            $"SELECT payload FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'documents.scale_ticket_issued.v1'")).RootElement;
        (ledger.GetProperty("ticketId").GetGuid(), ledger.GetProperty("pdfHash").GetString()).Should().Be((ticket.Id, pdfHash));

        var address = host.TicketRenderer.Addresses.Single(a => a.AbsolutePath.EndsWith(envelope.ToString("D"), StringComparison.Ordinal));
        var verified = await VerifyAsync(envelope, address.Fragment.TrimStart('#'), pdfHash);
        (verified.GetProperty("type").GetString(), verified.GetProperty("reference").GetString(), verified.GetProperty("pdfMatches").GetBoolean())
            .Should().Be(("scale_ticket", "4201", true));
        verified.GetProperty("shiftCode").GetString().Should().BeEmpty("a ticket names no shift");
    }

    [Fact]
    public async Task A_ticket_prints_on_an_80_mm_roll_and_each_print_is_a_new_envelope()
    {
        var tenant = await ProvisionAsync();
        var ticket = host.Tickets.Add(Site(), 4202);

        using var roll = await PrintAsync(new Print(tenant, ticket.Id, "80mm"));
        using var again = await PrintAsync(new Print(tenant, ticket.Id, "80mm"));

        (roll.StatusCode, again.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.OK));
        roll.Headers.GetValues(DocumentsModule.EnvelopeHeader).Single().Should().NotBe(again.Headers.GetValues(DocumentsModule.EnvelopeHeader).Single());
        (await RowAsync($"SELECT count(*)::text FROM documents.envelopes WHERE subject_id = '{ticket.Id}'")).Should().Be("2");
    }

    [Fact]
    [Trait("Story", "US-P3-WB-02")]
    public async Task A_delivery_note_is_its_own_document_ledgered_and_verified_as_a_delivery_note()
    {
        var tenant = await ProvisionAsync();
        var ticket = host.Tickets.Add(Site(), 4204);

        using var response = await PrintAsync(new Print(tenant, ticket.Id, "80mm") { Path = "delivery-notes" });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        response.Content.Headers.ContentDisposition!.FileName.Should().Be($"delivery-note-{ticket.Id:D}.pdf");
        var envelope = Guid.Parse(response.Headers.GetValues(DocumentsModule.EnvelopeHeader).Single());
        var pdfHash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(await response.Content.ReadAsByteArrayAsync(Ct)));
        (await RowAsync($"SELECT type || '|' || subject_id || '|' || reference FROM documents.envelopes WHERE id = '{envelope}'"))
            .Should().Be($"delivery_note|{ticket.Id}|4204");
        var ledger = JsonDocument.Parse(await RowAsync(
            $"SELECT payload FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'documents.scale_ticket_issued.v1'")).RootElement;
        (ledger.GetProperty("ticketId").GetGuid(), ledger.GetProperty("document").GetString()).Should().Be((ticket.Id, "delivery_note"));
        var address = host.TicketRenderer.Addresses.Single(a => a.AbsolutePath.EndsWith(envelope.ToString("D"), StringComparison.Ordinal));
        var verified = await VerifyAsync(envelope, address.Fragment.TrimStart('#'), pdfHash);
        (verified.GetProperty("type").GetString(), verified.GetProperty("pdfMatches").GetBoolean()).Should().Be(("delivery_note", true));
    }

    [Fact]
    [Trait("Story", "US-P3-WB-05")]
    [Trait("TestCase", "TC-P3-WB-022")]
    public async Task A_daily_close_is_printed_as_its_own_document_ledgered_and_verified_as_a_close()
    {
        var tenant = await ProvisionAsync();
        var close = host.Tickets.AddClose(Site());

        using var response = await PrintAsync(new Print(tenant, close.Id, "a5") { Path = "daily-closes" });
        using var unknown = await PrintAsync(new Print(tenant, Guid.CreateVersion7(), "a5") { Path = "daily-closes" });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentDisposition!.FileName.Should().Be($"daily-close-{close.Id:D}.pdf");
        var envelope = Guid.Parse(response.Headers.GetValues(DocumentsModule.EnvelopeHeader).Single());
        var pdfHash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(await response.Content.ReadAsByteArrayAsync(Ct)));
        (await RowAsync($"SELECT type || '|' || subject_id || '|' || reference || '|' || shift_date FROM documents.envelopes WHERE id = '{envelope}'"))
            .Should().Be($"daily_close|{close.Id}|2026-12-02|2026-12-02");
        var ledger = JsonDocument.Parse(await RowAsync(
            $"SELECT payload FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'documents.daily_close_issued.v1'")).RootElement;
        (ledger.GetProperty("closeId").GetGuid(), ledger.GetProperty("pdfHash").GetString()).Should().Be((close.Id, pdfHash));
        var address = host.TicketRenderer.Addresses.Single(a => a.AbsolutePath.EndsWith(envelope.ToString("D"), StringComparison.Ordinal));
        var verified = await VerifyAsync(envelope, address.Fragment.TrimStart('#'), pdfHash);
        (verified.GetProperty("type").GetString(), verified.GetProperty("reference").GetString(), verified.GetProperty("pdfMatches").GetBoolean())
            .Should().Be(("daily_close", "2026-12-02", true));
    }

    [Fact]
    [Trait("Story", "US-P3-WB-03")]
    public async Task An_orders_note_is_its_own_document_ledgered_with_the_order_and_verified_as_such()
    {
        var tenant = await ProvisionAsync();
        var order = host.Tickets.AddOrder(Site());

        using var response = await PrintAsync(new Print(tenant, order.Id, "a5&day=2026-12-02") { Path = "delivery-notes/orders" });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var envelope = Guid.Parse(response.Headers.GetValues(DocumentsModule.EnvelopeHeader).Single());
        var pdfHash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(await response.Content.ReadAsByteArrayAsync(Ct)));
        (await RowAsync($"SELECT type || '|' || subject_id || '|' || reference FROM documents.envelopes WHERE id = '{envelope}'"))
            .Should().Be($"order_delivery_note|{order.Id}|2026-12-02");
        var ledger = JsonDocument.Parse(await RowAsync(
            $"SELECT payload FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'documents.order_delivery_note_issued.v1'")).RootElement;
        ledger.GetProperty("orderId").GetGuid().Should().Be(order.Id);
        var address = host.TicketRenderer.Addresses.Single(a => a.AbsolutePath.EndsWith(envelope.ToString("D"), StringComparison.Ordinal));
        var verified = await VerifyAsync(envelope, address.Fragment.TrimStart('#'), pdfHash);
        (verified.GetProperty("type").GetString(), verified.GetProperty("pdfMatches").GetBoolean()).Should().Be(("order_delivery_note", true));
    }

    [Fact]
    public async Task An_unknown_ticket_is_not_found_and_an_unknown_format_is_refused()
    {
        var tenant = await ProvisionAsync();
        var ticket = host.Tickets.Add(Site(), 4203);

        using var unknown = await PrintAsync(new Print(tenant, Guid.CreateVersion7(), "a5"));
        using var format = await PrintAsync(new Print(tenant, ticket.Id, "a4"));

        (unknown.StatusCode, format.StatusCode).Should().Be((HttpStatusCode.NotFound, HttpStatusCode.BadRequest));
    }

    /// <summary>A print request: whose ticket, which one, which format, and which document (the ticket, or its delivery note).</summary>
    private sealed record Print(Guid Tenant, Guid Ticket, string Format)
    {
        public string Path { get; init; } = "scale-tickets";
    }

    private Guid Site()
    {
        var site = new SiteSummary(Guid.CreateVersion7(), "NORD", "Carrière Nord", "Africa/Tunis", false);
        host.Field.Sites[site.Id] = site;
        return site.Id;
    }

    private async Task<HttpResponseMessage> PrintAsync(Print print)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/documents/{print.Path}/{print.Ticket}?format={print.Format}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.ForTenant(print.Tenant, "admin-1"));
        return await host.Client.SendAsync(request, Ct);
    }

    private async Task<JsonElement> VerifyAsync(Guid envelope, string token, string pdfHash)
    {
        using var response = await host.Client.PostAsJsonAsync($"/api/v1/documents/verify/{envelope}", new { token, pdfHash }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<string> RowAsync(string sql)
    {
        await using var admin = new NpgsqlConnection(host.Database.Admin);
        await admin.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, admin);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    private async Task<Guid> ProvisionAsync()
    {
        var slug = $"t-{Guid.NewGuid():N}"[..20];
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/tenancy/tenants") { Content = JsonContent.Create(new { slug, name = $"Carrière {slug}" }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.ForPlatformOperator());
        using var response = await host.Client.SendAsync(request, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }
}
