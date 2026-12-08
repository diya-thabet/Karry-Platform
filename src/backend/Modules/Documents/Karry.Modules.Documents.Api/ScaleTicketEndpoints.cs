using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Documents.Application;
using Karry.Modules.Documents.Domain;
using Karry.SharedKernel.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Documents.Api;

/// <summary>A ticket's print (or its delivery note's): <c>format</c> <c>a5</c> (default) or <c>80mm</c>, <c>language</c> <c>fr</c> (default) or <c>en</c>.</summary>
public sealed record TicketPdfRequest([FromRoute(Name = "ticketId")] Guid TicketId, [FromQuery(Name = "format")] string? Format, [FromQuery(Name = "language")] string? Language)
{
    public static readonly Error FormatInvalid = Error.Validation("documents.ticket_format_invalid", "The format is a5 or 80mm.");

    public Result<TicketPrint> Print() => PrintOf(Format, Language);

    /// <summary>The print asked for: <c>a5</c> (default) or <c>80mm</c>, in <c>fr</c> (default) or <c>en</c>.</summary>
    public static Result<TicketPrint> PrintOf(string? format, string? language) => (format ?? "a5") switch
    {
        "a5" => new TicketPrint(TicketLayout.A5, language ?? "fr"),
        "80mm" => new TicketPrint(TicketLayout.Roll80, language ?? "fr"),
        _ => FormatInvalid,
    };
}

/// <summary>A daily close's print: <c>format</c> <c>a5</c> (default) or <c>80mm</c>, <c>language</c> <c>fr</c> (default) or <c>en</c>.</summary>
public sealed record ClosePdfRequest([FromRoute(Name = "closeId")] Guid CloseId, [FromQuery(Name = "format")] string? Format, [FromQuery(Name = "language")] string? Language);

/// <summary>An order's delivery note of a day: <c>day</c> on the site's clock, <c>format</c> and <c>language</c> as for a ticket.</summary>
public sealed record OrderNotePdfRequest
{
    [FromRoute(Name = "orderId")]
    public required Guid OrderId { get; init; }

    [FromQuery(Name = "day")]
    public DateOnly? Day { get; init; }

    [FromQuery(Name = "format")]
    public string? Format { get; init; }

    [FromQuery(Name = "language")]
    public string? Language { get; init; }
}

/// <summary>
/// A scale ticket's PDF (ADR-0044, US-P3-WB-01 AC5) and its delivery note (ADR-0051 §4), under <c>/api/v1/documents</c>.
/// Whoever may print a ticket may print its note, which carries less (never a price).
/// </summary>
internal static class ScaleTicketEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        Pdf(endpoints.MapGet("/scale-tickets/{ticketId:guid}", IssueAsync)).WithName("IssueScaleTicketPdf");
        Pdf(endpoints.MapGet("/delivery-notes/{ticketId:guid}", IssueNoteAsync)).WithName("IssueDeliveryNotePdf");
        Pdf(endpoints.MapGet("/daily-closes/{closeId:guid}", IssueCloseAsync)).WithName("IssueDailyClosePdf");
        Pdf(endpoints.MapGet("/delivery-notes/orders/{orderId:guid}", IssueOrderNoteAsync)).WithName("IssueOrderDeliveryNotePdf");
    }

    private static RouteHandlerBuilder Pdf(RouteHandlerBuilder route) => route
        .RequirePermission(DocumentsPermissions.ScaleTicketsRead)
        .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound);

    /// <summary>A ticket's delivery note as a PDF: the ticket for the customer, without its price; a new envelope each call.</summary>
    private static Task<Results<FileContentHttpResult, ProblemHttpResult>> IssueNoteAsync(
        [AsParameters] TicketPdfRequest request, HttpResponse response, [FromServices] ScaleTicketIssuing issuing, CancellationToken cancellationToken) =>
        PdfAsync(new PdfCall(request, DocumentEnvelope.DeliveryNote, "delivery-note"), response, issuing, cancellationToken);

    /// <summary>
    /// Prints a ticket of the caller's sites as a PDF: their view of it (no price for a role that may not read prices),
    /// its content hash and a QR to its public verification. Each call issues a new envelope (header
    /// <c>X-Karry-Envelope</c>), ledgered with both hashes and the ticket.
    /// </summary>
    private static Task<Results<FileContentHttpResult, ProblemHttpResult>> IssueAsync(
        [AsParameters] TicketPdfRequest request, HttpResponse response, [FromServices] ScaleTicketIssuing issuing, CancellationToken cancellationToken) =>
        PdfAsync(new PdfCall(request, DocumentEnvelope.ScaleTicket, "ticket"), response, issuing, cancellationToken);

    /// <summary>
    /// A daily close of the caller's sites as a PDF (ADR-0051 §6): the totals the weighmaster signed, the tickets that came
    /// after it, a QR to its public verification; a new envelope each call (header <c>X-Karry-Envelope</c>).
    /// </summary>
    private static async Task<Results<FileContentHttpResult, ProblemHttpResult>> IssueCloseAsync(
        [AsParameters] ClosePdfRequest request, HttpResponse response, [FromServices] DailyCloseIssuing issuing, CancellationToken cancellationToken)
    {
        var print = TicketPdfRequest.PrintOf(request.Format, request.Language);
        var result = print.IsSuccess ? await issuing.IssueAsync(request.CloseId, print.Value, cancellationToken).ConfigureAwait(false) : print.Error;
        return result.IsSuccess ? File(response, result.Value, $"daily-close-{request.CloseId:D}.pdf") : result.Error.ToProblem();
    }

    /// <summary>
    /// The delivery note of an order's day as a PDF (ADR-0051 §4): its loads and their total, no price, a QR to its public
    /// verification; a new envelope each call. 404 when nothing was delivered that day.
    /// </summary>
    private static async Task<Results<FileContentHttpResult, ProblemHttpResult>> IssueOrderNoteAsync(
        [AsParameters] OrderNotePdfRequest request, HttpResponse response, [FromServices] OrderNoteIssuing issuing, CancellationToken cancellationToken)
    {
        var print = TicketPdfRequest.PrintOf(request.Format, request.Language);
        var result = print.IsSuccess
            ? await issuing.IssueAsync(new OrderNoteRequest(request.OrderId, request.Day), print.Value, cancellationToken).ConfigureAwait(false)
            : print.Error;
        return result.IsSuccess ? File(response, result.Value, $"delivery-note-{request.OrderId:D}-{request.Day:yyyy-MM-dd}.pdf") : result.Error.ToProblem();
    }

    private static async Task<Results<FileContentHttpResult, ProblemHttpResult>> PdfAsync(
        PdfCall call, HttpResponse response, ScaleTicketIssuing issuing, CancellationToken cancellationToken)
    {
        var (request, document, file) = call;
        var print = request.Print();
        var result = print.IsSuccess
            ? await issuing.IssueAsync(request.TicketId, print.Value with { Document = document }, cancellationToken).ConfigureAwait(false)
            : print.Error;
        return result.IsSuccess ? File(response, result.Value, $"{file}-{request.TicketId:D}.pdf") : result.Error.ToProblem();
    }

    /// <summary>The issued PDF, never cached, with its envelope's ID in a header.</summary>
    private static FileContentHttpResult File(HttpResponse response, IssuedDocument issued, string name)
    {
        response.Headers[DocumentsModule.EnvelopeHeader] = issued.EnvelopeId.ToString("D");
        response.Headers.CacheControl = "no-store";
        return TypedResults.File(issued.Pdf, "application/pdf", name);
    }

    /// <summary>A print asked for: the request, which document of the ticket, and the file name's start.</summary>
    private sealed record PdfCall(TicketPdfRequest Request, string Document, string File);
}
