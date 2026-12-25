using System.Net;
using System.Text;
using Karry.Modules.Documents.Api;

namespace Karry.Modules.Documents.Tests;

/// <summary>
/// A scale ticket's PDF (ADR-0044, US-P3-WB-01 AC5, TC-P3-WB-001): issued on A5 or an 80 mm roll with an envelope whose
/// hashes and ticket are ledgered, and whose QR opens the public page, which names the ticket's number.
/// </summary>
[Trait("Story", "US-P3-WB-01")]
public sealed class ScaleTicketIssuingTests(DocumentsHost host) : IClassFixture<DocumentsHost>
{
    [Fact]
    [Trait("TestCase", "TC-P3-WB-001")]
    public async Task A_ticket_is_printed_on_a5_with_an_envelope_ledgered_and_its_qr_verifies_on_the_public_page()
    {
        var tenant = await host.ProvisionAsync();
        var ticket = host.Tickets.Add(host.Site(), 4201);

        var issued = await host.IssuedAsync(new Print(tenant, ticket.Id, "a5"));

        issued.MediaType.Should().Be("application/pdf");
        Encoding.Latin1.GetString(issued.Pdf).Should().StartWith("%PDF-").And.MatchRegex(@"/Subtype\s*/Image", "the QR is drawn");
        (await host.RowAsync($"SELECT type || '|' || subject_id || '|' || reference || '|' || pdf_hash FROM documents.envelopes WHERE id = '{issued.Envelope}'"))
            .Should().Be($"scale_ticket|{ticket.Id}|4201|{issued.PdfHash}");
        var ledger = await host.LedgerAsync(tenant, "documents.scale_ticket_issued.v1");
        (ledger.GetProperty("ticketId").GetGuid(), ledger.GetProperty("pdfHash").GetString()).Should().Be((ticket.Id, issued.PdfHash));

        var verified = await host.VerifyAsync(issued);
        (verified.GetProperty("type").GetString(), verified.GetProperty("reference").GetString(), verified.GetProperty("pdfMatches").GetBoolean())
            .Should().Be(("scale_ticket", "4201", true));
        verified.GetProperty("shiftCode").GetString().Should().BeEmpty("a ticket names no shift");
    }

    [Fact]
    public async Task A_ticket_prints_on_an_80_mm_roll_and_each_print_is_a_new_envelope()
    {
        var tenant = await host.ProvisionAsync();
        var ticket = host.Tickets.Add(host.Site(), 4202);

        using var roll = await host.PrintAsync(new Print(tenant, ticket.Id, "80mm"));
        using var again = await host.PrintAsync(new Print(tenant, ticket.Id, "80mm"));

        (roll.StatusCode, again.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.OK));
        roll.Headers.GetValues(DocumentsModule.EnvelopeHeader).Single().Should().NotBe(again.Headers.GetValues(DocumentsModule.EnvelopeHeader).Single());
        (await host.RowAsync($"SELECT count(*)::text FROM documents.envelopes WHERE subject_id = '{ticket.Id}'")).Should().Be("2");
    }

    [Fact]
    [Trait("Story", "US-P3-WB-02")]
    public async Task A_delivery_note_is_its_own_document_ledgered_and_verified_as_a_delivery_note()
    {
        var tenant = await host.ProvisionAsync();
        var ticket = host.Tickets.Add(host.Site(), 4204);

        var issued = await host.IssuedAsync(new Print(tenant, ticket.Id, "80mm") { Path = "delivery-notes" });

        issued.FileName.Should().Be($"delivery-note-{ticket.Id:D}.pdf");
        await host.IsVerifiedAsAsync(issued, $"delivery_note|{ticket.Id}|4204");
        var ledger = await host.LedgerAsync(tenant, "documents.scale_ticket_issued.v1");
        (ledger.GetProperty("ticketId").GetGuid(), ledger.GetProperty("document").GetString()).Should().Be((ticket.Id, "delivery_note"));
    }

    [Fact]
    [Trait("Story", "US-P3-WB-05")]
    [Trait("TestCase", "TC-P3-WB-022")]
    public async Task A_daily_close_is_printed_as_its_own_document_ledgered_and_verified_as_a_close()
    {
        var tenant = await host.ProvisionAsync();
        var close = host.Tickets.AddClose(host.Site());

        var issued = await host.IssuedAsync(new Print(tenant, close.Id, "a5") { Path = "daily-closes" });
        using var unknown = await host.PrintAsync(new Print(tenant, Guid.CreateVersion7(), "a5") { Path = "daily-closes" });

        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        issued.FileName.Should().Be($"daily-close-{close.Id:D}.pdf");
        (await host.RowAsync($"SELECT type || '|' || subject_id || '|' || reference || '|' || shift_date FROM documents.envelopes WHERE id = '{issued.Envelope}'"))
            .Should().Be($"daily_close|{close.Id}|2026-12-02|2026-12-02");
        var ledger = await host.LedgerAsync(tenant, "documents.daily_close_issued.v1");
        (ledger.GetProperty("closeId").GetGuid(), ledger.GetProperty("pdfHash").GetString()).Should().Be((close.Id, issued.PdfHash));
        var verified = await host.VerifyAsync(issued);
        (verified.GetProperty("type").GetString(), verified.GetProperty("reference").GetString(), verified.GetProperty("pdfMatches").GetBoolean())
            .Should().Be(("daily_close", "2026-12-02", true));
    }

    [Fact]
    [Trait("Story", "US-P3-WB-03")]
    public async Task An_orders_note_is_its_own_document_ledgered_with_the_order_and_verified_as_such()
    {
        var tenant = await host.ProvisionAsync();
        var order = host.Tickets.AddOrder(host.Site());

        var issued = await host.IssuedAsync(new Print(tenant, order.Id, "a5&day=2026-12-02") { Path = "delivery-notes/orders" });

        await host.IsVerifiedAsAsync(issued, $"order_delivery_note|{order.Id}|2026-12-02");
        var ledger = await host.LedgerAsync(tenant, "documents.order_delivery_note_issued.v1");
        ledger.GetProperty("orderId").GetGuid().Should().Be(order.Id);
    }

    [Fact]
    public async Task An_unknown_ticket_is_not_found_and_an_unknown_format_is_refused()
    {
        var tenant = await host.ProvisionAsync();
        var ticket = host.Tickets.Add(host.Site(), 4203);

        using var unknown = await host.PrintAsync(new Print(tenant, Guid.CreateVersion7(), "a5"));
        using var format = await host.PrintAsync(new Print(tenant, ticket.Id, "a4"));

        (unknown.StatusCode, format.StatusCode).Should().Be((HttpStatusCode.NotFound, HttpStatusCode.BadRequest));
    }
}
