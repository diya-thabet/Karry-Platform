using System.Globalization;
using System.Security.Cryptography;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Documents.Domain;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Sales.Contracts;
using Karry.Modules.Tenancy.Contracts;
using Karry.Modules.Weighbridge.Contracts;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using Microsoft.Extensions.Options;
using NodaTime;

namespace Karry.Modules.Documents.Application;

/// <summary>How a ticket is printed: on an A5 sheet, or on an 80 mm receipt roll.</summary>
public enum TicketLayout
{
    A5,
    Roll80,
}

/// <summary>
/// A print of a ticket: its layout, the language of its labels (<c>fr</c> or <c>en</c>), and which document: the ticket
/// (<see cref="DocumentEnvelope.ScaleTicket"/>, the default) or its delivery note (<see cref="DocumentEnvelope.DeliveryNote"/>).
/// </summary>
public sealed record TicketPrint(TicketLayout Layout, string Language)
{
    public string Document { get; init; } = DocumentEnvelope.ScaleTicket;
}

/// <summary>Draws a scale ticket as a PDF (Documents.Infrastructure: PDFsharp + MigraDoc).</summary>
public interface IScaleTicketRenderer
{
    byte[] Render(ScaleTicketContent content, Uri verification, TicketPrint print);
}

/// <summary>A ticket ready to print: its content as the reader sees it, which ticket, its site, and its day there.</summary>
public sealed record TicketReport(ScaleTicketContent Content, Guid TicketId, Guid SiteId, DateOnly Day);

/// <summary>Where a ticket's document reads from: the ticket (Weighbridge), its customer and product (Sales), the site and the company.</summary>
public sealed record TicketDocumentSources(ITicketFacts Tickets, ISalesDirectory Sales, ISiteDirectory Sites, ITenantDirectory Tenants);

/// <summary>
/// One ticket before masking: its facts, and what the other modules name (company, site, customer, product), with the
/// site's time zone. Site-scoped, so a reader's field access on that site applies to the price.
/// </summary>
public sealed record TicketRow : ISiteScoped
{
    public required TicketFacts Facts { get; init; }

    public required string Company { get; init; }

    public required DocumentSite Site { get; init; }

    public required string Customer { get; init; }

    public required string Product { get; init; }

    public required DateTimeZone Zone { get; init; }

    Guid? ISiteScoped.SiteId => Facts.SiteId;

    /// <summary>An instant as the site's local time, to the minute.</summary>
    public string Local(DateTimeOffset at) =>
        Instant.FromDateTimeOffset(at).InZone(Zone).LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public DateOnly Day
    {
        get
        {
            var date = Instant.FromDateTimeOffset(Facts.SecondPass.At).InZone(Zone).Date;
            return new DateOnly(date.Year, date.Month, date.Day);
        }
    }
}

/// <summary>
/// A scale ticket's printed content (ADR-0044, US-P3-WB-01 AC5): read through the owning modules' contracts in the
/// current company (RLS), of the reader's sites only (another site's ticket does not exist for them), then masked with
/// the API's decision (<see cref="SensitiveExport"/>): a reader who may not see prices prints no price.
/// </summary>
public sealed class ScaleTicketContents(TicketDocumentSources sources, ICallerAccess caller, ITenantContext tenant)
{
    public const string PriceField = "sales.prices.unit-price";

    public static readonly Error NotFound = Error.NotFound("documents.ticket_not_found", "No such ticket on your sites.");

    /// <summary>The lines a ticket prints, in order; a line without a value (no driver, no volume) is left out.</summary>
    private static readonly ExportColumn<TicketRow>[] Columns =
    [
        new("issued_at", row => row.Local(row.Facts.IssuedAt)),
        new("direction", row => row.Facts.Direction),
        new("truck", row => row.Facts.TruckPlate),
        new("driver", row => row.Facts.Driver),
        new("customer", row => row.Customer),
        new("product", row => row.Product),
        new("first_pass", row => Pass(row, row.Facts.FirstPass)),
        new("second_pass", row => Pass(row, row.Facts.SecondPass)),
        new("net", row => Text(row.Facts.NetKg, "0") + " kg"),
        new("tonnes", row => Text(row.Facts.Tonnes, "0.000") + " t"),
        new("volume", row => row.Facts.CubicMetresLoose is { } volume ? Text(volume, "0.000") + " m³" : null),
        new("unit_price", row => $"{Text(row.Facts.UnitPrice, "0.000")} {row.Facts.Currency}/{row.Facts.Basis}", PriceField),
        new("amount", row => $"{Text(row.Facts.Amount, "0.000")} {row.Facts.Currency}", PriceField),
        new("flags", row => string.Join(", ", row.Facts.Flags)),
    ];

    /// <summary>
    /// The lines of a delivery note (ADR-0051 §4), in order: the paper that goes with the truck, so never a price, whoever
    /// prints it; the quantity in the unit the customer buys in; who signed; whether the ticket is reversed.
    /// </summary>
    private static readonly ExportColumn<TicketRow>[] NoteColumns =
    [
        new("issued_at", row => row.Local(row.Facts.IssuedAt)),
        new("truck", row => row.Facts.TruckPlate),
        new("driver", row => row.Facts.Driver),
        new("customer", row => row.Customer),
        new("product", row => row.Product),
        new("quantity", row => Quantity(row.Facts)),
        new("net", row => Text(row.Facts.NetKg, "0") + " kg"),
        new("weighmaster_signature", _ => "signed"),
        new("customer_signature", row => row.Facts.CustomerSigned ? "signed" : null),
        new("reversal", row => row.Facts.Reversal),
    ];

    public Task<Result<TicketReport>> OfTicketAsync(Guid ticketId, CancellationToken cancellationToken) =>
        OfDocumentAsync(ticketId, DocumentEnvelope.ScaleTicket, cancellationToken);

    /// <summary>The content of the ticket (<see cref="DocumentEnvelope.ScaleTicket"/>) or of its delivery note, as the reader sees it.</summary>
    public async Task<Result<TicketReport>> OfDocumentAsync(Guid ticketId, string document, CancellationToken cancellationToken)
    {
        var facts = await sources.Tickets.FindAsync(ticketId, cancellationToken).ConfigureAwait(false);
        if (facts is null || !caller.Current.ScopeOf(DocumentsPermissions.ScaleTicketsRead).CoversSite(facts.SiteId))
        {
            return NotFound;
        }

        var row = await RowAsync(facts, cancellationToken).ConfigureAwait(false);
        var reader = caller.Current;
        var columns = document == DocumentEnvelope.DeliveryNote ? NoteColumns : Columns;
        var lines = SensitiveExport.Columns(reader, columns, [row])
            .Select(column => new TicketLine(column.Header, SensitiveExport.Cell(reader, column, row)?.ToString() ?? string.Empty))
            .Where(line => line.Value.Length > 0);
        var content = new ScaleTicketContent(row.Company, row.Site, Reference(facts), [.. lines]) { Type = document };
        return new TicketReport(content, facts.Id, facts.SiteId, row.Day);
    }

    /// <summary>The number as printed: the site's number, then the provisional one it replaced; or the provisional one alone.</summary>
    public static string Reference(TicketFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var number = facts.Number?.ToString(CultureInfo.InvariantCulture);
        return (number, facts.ProvisionalNumber) switch
        {
            ({ } final, { } provisional) => $"{final} ({provisional})",
            ({ } final, null) => final,
            _ => facts.ProvisionalNumber ?? string.Empty,
        };
    }

    private async Task<TicketRow> RowAsync(TicketFacts facts, CancellationToken cancellationToken)
    {
        var company = tenant.Current ?? throw new InvalidOperationException("A document belongs to a company.");
        var name = (await sources.Tenants.FindAsync(company, cancellationToken).ConfigureAwait(false))?.Name ?? string.Empty;
        var site = await sources.Sites.FindAsync(facts.SiteId, cancellationToken).ConfigureAwait(false);
        var product = await sources.Sales.ProductAsync(facts.ProductId, cancellationToken).ConfigureAwait(false);
        return new TicketRow
        {
            Facts = facts,
            Company = name,
            Site = new DocumentSite(site?.Code ?? string.Empty, site?.Name ?? string.Empty),
            Customer = await CustomerAsync(facts.CustomerId, cancellationToken).ConfigureAwait(false),
            Product = product?.Name ?? string.Empty,
            Zone = ZoneOf(site?.TimeZone),
        };
    }

    /// <summary>The customer as printed: its code and legal name; nothing for a ticket without one.</summary>
    private async Task<string> CustomerAsync(Guid? customerId, CancellationToken cancellationToken)
    {
        if (customerId is not { } id)
        {
            return string.Empty;
        }

        var customer = await sources.Sales.CustomerAsync(id, cancellationToken).ConfigureAwait(false);
        return customer is null ? string.Empty : $"{customer.Code} {customer.LegalName}".Trim();
    }

    /// <summary>The site's time zone, UTC when the site or its zone is unknown.</summary>
    private static DateTimeZone ZoneOf(string? timeZone) =>
        timeZone is null ? DateTimeZone.Utc : DateTimeZoneProviders.Tzdb.GetZoneOrNull(timeZone) ?? DateTimeZone.Utc;

    private static string Pass(TicketRow row, TicketPassFacts pass) =>
        $"{Text(pass.Kg, "0")} kg, {row.Local(pass.At)}" + (pass.Source == "stored_tare" ? ", stored tare" : string.Empty);

    private static string Text(decimal value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>What the customer buys: loose m³ for a customer invoiced by volume, else tonnes.</summary>
    private static string Quantity(TicketFacts facts) =>
        facts is { Basis: "m3-loose", CubicMetresLoose: { } volume } ? Text(volume, "0.000") + " m³" : Text(facts.Tonnes, "0.000") + " t";
}

/// <summary>Where an issued document goes and how it is made: the envelopes, the renderer, the settings, the issuer.</summary>
public sealed record DocumentOutput(IDocumentEnvelopeStore Store, IScaleTicketRenderer Renderer, IOptions<DocumentsOptions> Options, ICallerAccess Caller);

/// <summary>
/// Issues a scale ticket's PDF (ADR-0044, ADR-0040 §3): the reader's content, a new envelope with a fresh token, the PDF
/// with the content hash and the QR, then the envelope saved with its ledger entry (both hashes and the ticket). Each
/// print is a new envelope; the Workers add the server's signature later, as for a shift report.
/// </summary>
public sealed class ScaleTicketIssuing(ScaleTicketContents contents, DocumentOutput output, ITenantContext tenant, TimeProvider clock)
{
    public async Task<Result<IssuedDocument>> IssueAsync(Guid ticketId, TicketPrint print, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(print);
        var report = await contents.OfDocumentAsync(ticketId, print.Document, cancellationToken).ConfigureAwait(false);
        if (!report.IsSuccess)
        {
            return report.Error;
        }

        var company = tenant.Current ?? throw new InvalidOperationException("A document belongs to a company.");
        var id = EntityId.New<DocumentEnvelopeId>(clock);
        var token = DocumentEnvelope.NewToken();
        var (content, ticket, site, day) = report.Value;
        var pdf = output.Renderer.Render(content, output.Options.Value.VerificationFor(id.Value, token), print);
        var pdfHash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(pdf));
        output.Store.Add(DocumentEnvelope.IssueScaleTicket(clock, company, new TicketDocument
        {
            Id = id,
            SiteId = site,
            TicketId = ticket,
            Reference = content.Reference,
            Day = day,
            ContentHash = content.Hash(),
            PdfHash = pdfHash,
            Token = token,
            IssuedBy = output.Caller.Subject,
            Type = print.Document,
        }));
        await output.Store.SaveAsync(cancellationToken).ConfigureAwait(false);
        return new IssuedDocument(id.Value, pdf, content.Hash(), pdfHash);
    }
}
