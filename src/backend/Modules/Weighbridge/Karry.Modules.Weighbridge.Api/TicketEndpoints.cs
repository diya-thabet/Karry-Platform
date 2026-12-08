using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Weighbridge.Api;

/// <summary>Scale tickets for the portal (US-P3-WB-01): of the caller's sites only, newest first. Tickets are issued by desks (sync).</summary>
internal static class TicketEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/tickets", ListAsync)
            .RequirePermission(WeighbridgePermissions.TicketsRead)
            .WithName("ListScaleTickets");

        endpoints.MapGet("/tickets/export", ExportAsync)
            .RequirePermission(WeighbridgePermissions.TicketsRead)
            .Produces(StatusCodes.Status200OK, contentType: CsvText.ContentType, additionalContentTypes: XlsxContentType)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ExportScaleTickets");

        endpoints.MapGet("/tickets/{ticketId:guid}", GetAsync)
            .RequirePermission(WeighbridgePermissions.TicketsRead)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetScaleTicket");
    }

    /// <summary>
    /// <c>siteId</c>, <c>customerId</c>, <c>productId</c>: one of each (else any of the caller's sites); <c>from</c>
    /// (inclusive) and <c>to</c> (exclusive): when issued, as instants; the newest 200.
    /// </summary>
    private static async Task<Ok<TicketListResponse>> ListAsync(
        [FromServices] TicketReading tickets, [AsParameters] TicketListQuery query, CancellationToken cancellationToken)
    {
        var found = await tickets.SearchAsync(query.ToQuery(), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new TicketListResponse([.. found.Select(TicketResponse.From)]));
    }

    private const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>
    /// The site's tickets of <c>from</c> to <c>to</c> (dates on the site's clock, both included, at most 92 days) for
    /// accounting, as <c>format</c> <c>csv</c> (the default) or <c>xlsx</c>.
    /// </summary>
    private static async Task<IResult> ExportAsync(
        [AsParameters] TicketExportQuery query, [FromServices] TicketExporting exporting, [FromServices] ITicketWorkbook workbook, CancellationToken cancellationToken)
    {
        var table = await exporting.TableAsync(new TicketExportRequest(query.SiteId, query.From, query.To), cancellationToken).ConfigureAwait(false);
        if (!table.IsSuccess)
        {
            return table.Error.ToProblem();
        }

        var name = $"tickets-{query.From:yyyy-MM-dd}-{query.To:yyyy-MM-dd}";
        return query.Format == "xlsx"
            ? TypedResults.File(workbook.Write(table.Value), XlsxContentType, $"{name}.xlsx")
            : TypedResults.File(TicketExporting.Csv(table.Value), CsvText.ContentType, $"{name}.csv");
    }

    private static async Task<Results<Ok<TicketResponse>, ProblemHttpResult>> GetAsync(
        Guid ticketId, [FromServices] TicketReading tickets, CancellationToken cancellationToken)
    {
        var result = await tickets.GetAsync(new ScaleTicketId(ticketId), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.Ok(TicketResponse.From(result.Value)) : result.Error.ToProblem();
    }
}

/// <summary>Which tickets to export, from the query string; each is checked after the site, so nullable.</summary>
internal sealed record TicketExportQuery
{
    [FromQuery(Name = "siteId")]
    public Guid? SiteId { get; init; }

    [FromQuery(Name = "from")]
    public DateOnly? From { get; init; }

    [FromQuery(Name = "to")]
    public DateOnly? To { get; init; }

    [FromQuery(Name = "format")]
    public string? Format { get; init; }
}

/// <summary>The ticket list's filters, from the query string.</summary>
internal sealed record TicketListQuery
{
    [FromQuery(Name = "siteId")]
    public Guid? SiteId { get; init; }

    [FromQuery(Name = "customerId")]
    public Guid? CustomerId { get; init; }

    [FromQuery(Name = "productId")]
    public Guid? ProductId { get; init; }

    [FromQuery(Name = "from")]
    public DateTimeOffset? From { get; init; }

    [FromQuery(Name = "to")]
    public DateTimeOffset? To { get; init; }

    public TicketQuery ToQuery() => new()
    {
        SiteId = SiteId,
        CustomerId = CustomerId,
        ProductId = ProductId,
        From = From,
        To = To,
        Take = TicketReading.MaxTake,
    };
}

public sealed record TicketListResponse(IReadOnlyList<TicketResponse> Items);

/// <summary>A weighing: <c>Kg</c> (whole kg), when, <c>Source</c> (manual or stored_tare), the indicator photo reference.</summary>
public sealed record PassResponse(decimal Kg, DateTimeOffset At, string Source, string? Photo)
{
    public static PassResponse From(Pass pass)
    {
        ArgumentNullException.ThrowIfNull(pass);
        return new(pass.Kg, pass.At, pass.Source == WeightSource.StoredTare ? "stored_tare" : "manual", pass.PhotoSha256);
    }
}

/// <summary>
/// A scale ticket (ADR-0044). <c>Number</c>: the site's sequence, or null while only <c>ProvisionalNumber</c> is known.
/// Masses in kg; <c>Tonnes</c> and <c>CubicMetresLoose</c> derived from the net; <c>Amount</c> at the frozen
/// <c>UnitPrice</c> in <c>Currency</c>, per <c>Basis</c> ("t" or "m3-loose").
/// </summary>
public sealed record TicketResponse
{
    public required Guid Id { get; init; }

    public required Guid SiteId { get; init; }

    public long? Number { get; init; }

    public string? ProvisionalNumber { get; init; }

    public required string Direction { get; init; }

    public required Guid TruckId { get; init; }

    public string? Driver { get; init; }

    public Guid? CustomerId { get; init; }

    public required Guid ProductId { get; init; }

    public required PassResponse FirstPass { get; init; }

    public required PassResponse SecondPass { get; init; }

    /// <summary>The customer's or driver's signature: the hash (<c>sha256:</c>) of its PNG, null when nobody signed.</summary>
    public string? CustomerSignature { get; init; }

    public required decimal NetKg { get; init; }

    public required decimal Tonnes { get; init; }

    public decimal? CubicMetresLoose { get; init; }

    public required string Basis { get; init; }

    /// <summary>The frozen unit price: Sales' sensitive field <c>sales.prices.unit-price</c> (masked for roles that may not read prices).</summary>
    [Sensitive("sales.prices.unit-price")]
    public required decimal? UnitPrice { get; init; }

    /// <summary>Price × quantity: masked with the unit price, which it would otherwise reveal.</summary>
    [Sensitive("sales.prices.unit-price")]
    public required decimal? Amount { get; init; }

    public required string Currency { get; init; }

    public required IReadOnlyList<string> Flags { get; init; }

    public required Guid Weighmaster { get; init; }

    public required DateTimeOffset IssuedAt { get; init; }

    /// <summary>The original ticket and its effective reversal, when this ticket corrects one (ADR-0051 §3).</summary>
    public TicketCorrection? Corrects { get; init; }

    public static TicketResponse From(ScaleTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        return new TicketResponse
        {
            Id = ticket.Id.Value,
            SiteId = ticket.SiteId,
            Number = ticket.Number,
            ProvisionalNumber = ticket.ProvisionalNumber,
            Direction = ticket.Direction.ToString().ToLowerInvariant(),
            TruckId = ticket.Parties.TruckId,
            Driver = ticket.Parties.Driver,
            CustomerId = ticket.Parties.CustomerId,
            ProductId = ticket.Parties.ProductId,
            FirstPass = PassResponse.From(ticket.FirstPass),
            SecondPass = PassResponse.From(ticket.SecondPass),
            CustomerSignature = ticket.Parties.CustomerSignature,
            NetKg = ticket.Amounts.NetKg,
            Tonnes = ticket.Amounts.Tonnes,
            CubicMetresLoose = ticket.Amounts.CubicMetresLoose,
            Basis = ticket.Sale.Basis == TicketBasis.CubicMetresLoose ? "m3-loose" : "t",
            UnitPrice = ticket.Sale.Price.UnitPrice,
            Amount = ticket.Amounts.Amount,
            Currency = ticket.Sale.Price.Currency,
            Flags = ticket.Flags,
            Weighmaster = ticket.Weighmaster,
            IssuedAt = ticket.IssuedAt,
            Corrects = ticket.Corrects,
        };
    }
}
