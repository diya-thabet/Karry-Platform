using System.Globalization;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Documents.Domain;
using Karry.Modules.Sales.Contracts;
using Karry.Modules.Weighbridge.Contracts;
using Karry.SharedKernel.Results;
using NodaTime;

namespace Karry.Modules.Documents.Application;

/// <summary>An order's delivery note asked for: the order and the day on its site's clock (required, checked after the order).</summary>
public sealed record OrderNoteRequest(Guid OrderId, DateOnly? Day);

/// <summary>
/// An order's delivery note of a day (ADR-0051 §4, US-P3-WB-03 AC1): the customer and product, a line per load weighed
/// that day (number, time, truck, quantity in the order's unit, whether the customer signed, where a reversal stands) and
/// their total, which leaves out an effectively reversed load. Never a price. Of the reader's sites only.
/// </summary>
public sealed class OrderNoteContents(TicketDocumentSources sources, ICallerAccess caller, ITenantContext tenant)
{
    public static readonly Error NotFound = Error.NotFound("documents.order_not_found", "No such order on your sites.");

    public static readonly Error NoDelivery = Error.NotFound("documents.order_note_empty", "Nothing was delivered on this order that day.");

    public static readonly Error DayRequired = Error.Validation("documents.order_note_day_required", "Say which day the note is of.");

    private const string CubicMetresLoose = "m3-loose";

    public async Task<Result<SubjectDocument>> OfOrderAsync(OrderNoteRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var order = await sources.Sales.OrderAsync(request.OrderId, cancellationToken).ConfigureAwait(false);
        if (order is null || !caller.Current.ScopeOf(DocumentsPermissions.ScaleTicketsRead).CoversSite(order.SiteId))
        {
            return NotFound;
        }

        if (request.Day is not { } day)
        {
            return DayRequired;
        }

        var query = new OrderDay { OrderId = order.Id, SiteId = order.SiteId, Day = day };
        var loads = await sources.Tickets.OfOrderDayAsync(query, cancellationToken).ConfigureAwait(false);
        if (loads.Count == 0)
        {
            return NoDelivery;
        }

        var content = await ContentAsync(order, loads, cancellationToken).ConfigureAwait(false);
        var reference = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return new SubjectDocument { Content = content with { Reference = reference }, SubjectId = order.Id, SiteId = order.SiteId, Day = day };
    }

    private async Task<ScaleTicketContent> ContentAsync(OrderSummary order, IReadOnlyList<TicketFacts> loads, CancellationToken cancellationToken)
    {
        var company = tenant.Current ?? throw new InvalidOperationException("A document belongs to a company.");
        var name = (await sources.Tenants.FindAsync(company, cancellationToken).ConfigureAwait(false))?.Name ?? string.Empty;
        var site = await sources.Sites.FindAsync(order.SiteId, cancellationToken).ConfigureAwait(false);
        var customer = await sources.Sales.CustomerAsync(order.CustomerId, cancellationToken).ConfigureAwait(false);
        var product = await sources.Sales.ProductAsync(order.ProductId, cancellationToken).ConfigureAwait(false);
        var zone = ScaleTicketContents.ZoneOf(site?.TimeZone);
        var counted = loads.Where(load => load.Reversal != "effective").Sum(load => Quantity(load, order.Unit));
        List<TicketLine> lines =
        [
            new("customer", customer is null ? string.Empty : $"{customer.Code} {customer.LegalName}".Trim()),
            new("product", product?.Name ?? string.Empty),
            .. loads.Select(load => new TicketLine(Code(load), Load(load, order.Unit, zone))),
            new("order_total", Measured(counted, order.Unit)),
            new("weighmaster_signature", "signed"),
        ];
        return new ScaleTicketContent(name, new DocumentSite(site?.Code ?? string.Empty, site?.Name ?? string.Empty), string.Empty, lines)
        {
            Type = DocumentEnvelope.OrderNote,
        };
    }

    /// <summary>A load's line: delivered, or where its reversal stands.</summary>
    private static string Code(TicketFacts load) => load.Reversal switch
    {
        "effective" => "load_reversed",
        "pending" => "load_pending",
        _ => "load",
    };

    /// <summary>Number, time on the site's clock, truck, quantity, and a mark when the customer or driver signed.</summary>
    private static string Load(TicketFacts load, string unit, DateTimeZone zone)
    {
        var at = Instant.FromDateTimeOffset(load.SecondPass.At).InZone(zone).LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);
        var line = $"{ScaleTicketContents.Reference(load)} · {at} · {load.TruckPlate} · {Measured(Quantity(load, unit), unit)}";
        return load.CustomerSigned ? line + " · ✓" : line;
    }

    private static decimal Quantity(TicketFacts load, string unit) => unit == CubicMetresLoose ? load.CubicMetresLoose ?? 0m : load.Tonnes;

    private static string Measured(decimal value, string unit) =>
        value.ToString("0.000", CultureInfo.InvariantCulture) + (unit == CubicMetresLoose ? " m³" : " t");
}

/// <summary>Issues an order's delivery note of a day: its content, then <see cref="SubjectDocumentIssuer"/>.</summary>
public sealed class OrderNoteIssuing(OrderNoteContents contents, SubjectDocumentIssuer issuer)
{
    public async Task<Result<IssuedDocument>> IssueAsync(OrderNoteRequest request, TicketPrint print, CancellationToken cancellationToken)
    {
        var document = await contents.OfOrderAsync(request, cancellationToken).ConfigureAwait(false);
        return document.IsSuccess
            ? await issuer.IssueAsync(document.Value, print, cancellationToken).ConfigureAwait(false)
            : document.Error;
    }
}
