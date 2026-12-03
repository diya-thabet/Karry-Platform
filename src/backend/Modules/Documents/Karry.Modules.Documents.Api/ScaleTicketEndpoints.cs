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

    public Result<TicketPrint> Print() => (Format ?? "a5") switch
    {
        "a5" => new TicketPrint(TicketLayout.A5, Language ?? "fr"),
        "80mm" => new TicketPrint(TicketLayout.Roll80, Language ?? "fr"),
        _ => FormatInvalid,
    };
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

    private static async Task<Results<FileContentHttpResult, ProblemHttpResult>> PdfAsync(
        PdfCall call, HttpResponse response, ScaleTicketIssuing issuing, CancellationToken cancellationToken)
    {
        var (request, document, file) = call;
        var print = request.Print();
        var result = print.IsSuccess
            ? await issuing.IssueAsync(request.TicketId, print.Value with { Document = document }, cancellationToken).ConfigureAwait(false)
            : print.Error;
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        response.Headers[DocumentsModule.EnvelopeHeader] = result.Value.EnvelopeId.ToString("D");
        response.Headers.CacheControl = "no-store";
        return TypedResults.File(result.Value.Pdf, "application/pdf", $"{file}-{request.TicketId:D}.pdf");
    }

    /// <summary>A print asked for: the request, which document of the ticket, and the file name's start.</summary>
    private sealed record PdfCall(TicketPdfRequest Request, string Document, string File);
}
