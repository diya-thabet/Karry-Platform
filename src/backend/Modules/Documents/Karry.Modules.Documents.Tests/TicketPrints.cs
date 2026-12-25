using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Karry.Modules.Documents.Api;
using Karry.Testing;

namespace Karry.Modules.Documents.Tests;

/// <summary>A print request: whose ticket, which one, which format, and which document (the ticket, or its delivery note).</summary>
internal sealed record Print(Guid Tenant, Guid Ticket, string Format)
{
    public string Path { get; init; } = "scale-tickets";
}

/// <summary>A document as it was handed out: its envelope, the file, and the file's hash.</summary>
internal sealed record Issued(Guid Envelope, byte[] Pdf, string? MediaType, string? FileName)
{
    public string PdfHash { get; } = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Pdf));
}

/// <summary>Prints the documents of a ticket, a close or an order, and checks them as a visitor would.</summary>
internal static class TicketPrints
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<HttpResponseMessage> PrintAsync(this DocumentsHost host, Print print)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/documents/{print.Path}/{print.Ticket}?format={print.Format}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.ForTenant(print.Tenant, "admin-1"));
        return await host.Client.SendAsync(request, Ct);
    }

    /// <summary>Prints a document that must come out.</summary>
    public static async Task<Issued> IssuedAsync(this DocumentsHost host, Print print)
    {
        using var response = await host.PrintAsync(print);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var headers = response.Content.Headers;
        return new Issued(Guid.Parse(response.Headers.GetValues(DocumentsModule.EnvelopeHeader).Single()), await response.Content.ReadAsByteArrayAsync(Ct),
            headers.ContentType!.MediaType, headers.ContentDisposition!.FileName);
    }

    /// <summary>What the public page says of the document, asked with the token of its QR and the hash of its PDF.</summary>
    public static async Task<JsonElement> VerifyAsync(this DocumentsHost host, Issued issued)
    {
        var address = host.TicketRenderer.Addresses.Single(a => a.AbsolutePath.EndsWith(issued.Envelope.ToString("D"), StringComparison.Ordinal));
        using var response = await host.Client.PostAsJsonAsync(
            $"/api/v1/documents/verify/{issued.Envelope}", new { token = address.Fragment.TrimStart('#'), pdfHash = issued.PdfHash }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    /// <summary>The envelope names <paramref name="document"/> (type, subject and reference), and the public page says it is of that type.</summary>
    public static async Task IsVerifiedAsAsync(this DocumentsHost host, Issued issued, string document)
    {
        (await host.RowAsync($"SELECT type || '|' || subject_id || '|' || reference FROM documents.envelopes WHERE id = '{issued.Envelope}'")).Should().Be(document);
        var verified = await host.VerifyAsync(issued);
        (verified.GetProperty("type").GetString(), verified.GetProperty("pdfMatches").GetBoolean()).Should().Be((document.Split('|')[0], true));
    }
}
