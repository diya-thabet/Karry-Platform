using System.Globalization;
using System.Security.Cryptography;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Documents.Domain;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Sales.Contracts;
using Karry.Modules.Tenancy.Contracts;
using Karry.Modules.Weighbridge.Contracts;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Results;
using NodaTime;

namespace Karry.Modules.Documents.Application;

/// <summary>Where a close's document reads from: the close (Weighbridge), the products and customers (Sales), the site and the company.</summary>
public sealed record CloseDocumentSources(IDayCloseFacts Closes, ISalesDirectory Sales, ISiteDirectory Sites, ITenantDirectory Tenants);

/// <summary>A close ready to print: its content, which close, its site and its day.</summary>
public sealed record CloseReport(ScaleTicketContent Content, Guid CloseId, Guid SiteId, DateOnly Day);

/// <summary>
/// A daily close's printed content (ADR-0051 §6, US-P3-WB-05): the day, when it was signed, the totals the weighmaster
/// signed (whole kg, then tonnes) and their hash, per product and per customer, and the tickets of that day that came
/// after it, never in its totals. No price: anyone who may print a ticket of the site may print its close.
/// </summary>
public sealed class DailyCloseContents(CloseDocumentSources sources, ICallerAccess caller, ITenantContext tenant)
{
    public static readonly Error NotFound = Error.NotFound("documents.close_not_found", "No such daily close on your sites.");

    public async Task<Result<CloseReport>> OfCloseAsync(Guid closeId, CancellationToken cancellationToken)
    {
        var close = await sources.Closes.FindAsync(closeId, cancellationToken).ConfigureAwait(false);
        if (close is null || !caller.Current.ScopeOf(DocumentsPermissions.ScaleTicketsRead).CoversSite(close.SiteId))
        {
            return NotFound;
        }

        var company = tenant.Current ?? throw new InvalidOperationException("A document belongs to a company.");
        var name = (await sources.Tenants.FindAsync(company, cancellationToken).ConfigureAwait(false))?.Name ?? string.Empty;
        var site = await sources.Sites.FindAsync(close.SiteId, cancellationToken).ConfigureAwait(false);
        List<TicketLine> lines =
        [
            new("closed_at", Local(close.ClosedAt, site?.TimeZone)),
            new("weighmaster_signature", "signed"),
            new("tickets", Text(close.Tickets)),
            new("net", Text(close.NetKg) + " kg"),
            new("tonnes", (close.NetKg / 1000m).ToString("0.000", CultureInfo.InvariantCulture) + " t"),
            new("reversed", Text(close.Reversed)),
        ];
        lines.AddRange(await ProductLinesAsync(close.Products, cancellationToken).ConfigureAwait(false));
        lines.AddRange(await CustomerLinesAsync(close.Customers, cancellationToken).ConfigureAwait(false));
        if (close.AfterClose > 0)
        {
            lines.Add(new("after_close", Text(close.AfterClose)));
        }

        lines.Add(new("totals_hash", close.TotalsHash));
        var reference = close.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var content = new ScaleTicketContent(name, new DocumentSite(site?.Code ?? string.Empty, site?.Name ?? string.Empty), reference, lines)
        {
            Type = DocumentEnvelope.DailyClose,
        };
        return new CloseReport(content, close.Id, close.SiteId, close.Day);
    }

    /// <summary>A line per product: its name, its tickets and their net.</summary>
    private async Task<List<TicketLine>> ProductLinesAsync(IReadOnlyList<CloseLineFacts> products, CancellationToken cancellationToken)
    {
        var lines = new List<TicketLine>();
        foreach (var line in products)
        {
            var product = line.Id is { } id ? await sources.Sales.ProductAsync(id, cancellationToken).ConfigureAwait(false) : null;
            lines.Add(new("product_total", Total(product?.Name ?? string.Empty, line)));
        }

        return lines;
    }

    /// <summary>A line per customer (its code and legal name), walk-in sales on a line of their own.</summary>
    private async Task<List<TicketLine>> CustomerLinesAsync(IReadOnlyList<CloseLineFacts> customers, CancellationToken cancellationToken)
    {
        var lines = new List<TicketLine>();
        foreach (var line in customers)
        {
            if (line.Id is not { } id)
            {
                lines.Add(new("walk_in_total", Total(null, line)));
                continue;
            }

            var customer = await sources.Sales.CustomerAsync(id, cancellationToken).ConfigureAwait(false);
            lines.Add(new("customer_total", Total(customer is null ? string.Empty : $"{customer.Code} {customer.LegalName}".Trim(), line)));
        }

        return lines;
    }

    /// <summary>A line of the totals as printed: who (when named), the tickets, the net.</summary>
    private static string Total(string? name, CloseLineFacts line)
    {
        var counted = $"{Text(line.Tickets)} × {Text(line.NetKg)} kg";
        return name is null ? counted : $"{name} · {counted}";
    }

    /// <summary>An instant on the site's clock, to the minute (UTC when the site or its zone is unknown).</summary>
    private static string Local(DateTimeOffset at, string? timeZone)
    {
        var zone = (timeZone is null ? null : DateTimeZoneProviders.Tzdb.GetZoneOrNull(timeZone)) ?? DateTimeZone.Utc;
        return Instant.FromDateTimeOffset(at).InZone(zone).LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Issues a daily close's PDF (ADR-0051 §6, ADR-0040 §3): the content, a new envelope with a fresh token, the PDF with
/// the content hash and the QR, then the envelope saved with its ledger entry. Each print is a new envelope.
/// </summary>
public sealed class DailyCloseIssuing(DailyCloseContents contents, DocumentOutput output, ITenantContext tenant, TimeProvider clock)
{
    public async Task<Result<IssuedDocument>> IssueAsync(Guid closeId, TicketPrint print, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(print);
        var report = await contents.OfCloseAsync(closeId, cancellationToken).ConfigureAwait(false);
        if (!report.IsSuccess)
        {
            return report.Error;
        }

        var company = tenant.Current ?? throw new InvalidOperationException("A document belongs to a company.");
        var id = EntityId.New<DocumentEnvelopeId>(clock);
        var token = DocumentEnvelope.NewToken();
        var (content, close, site, day) = report.Value;
        var pdf = output.Renderer.Render(content, output.Options.Value.VerificationFor(id.Value, token), print with { Document = DocumentEnvelope.DailyClose });
        var pdfHash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(pdf));
        output.Store.Add(DocumentEnvelope.IssueDailyClose(clock, company, new TicketDocument
        {
            Id = id,
            SiteId = site,
            TicketId = close,
            Reference = content.Reference,
            Day = day,
            ContentHash = content.Hash(),
            PdfHash = pdfHash,
            Token = token,
            IssuedBy = output.Caller.Subject,
            Type = DocumentEnvelope.DailyClose,
        }));
        await output.Store.SaveAsync(cancellationToken).ConfigureAwait(false);
        return new IssuedDocument(id.Value, pdf, content.Hash(), pdfHash);
    }
}
