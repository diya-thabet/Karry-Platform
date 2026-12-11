using System.Globalization;
using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Documents.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Documents.Api;

/// <summary>
/// The archive of the monthly savings and integrity reports (US-P3-INT-02 AC3): what was made, and each PDF as it was
/// signed. A report is made by the job, never on request.
/// </summary>
internal static class MonthlyReportEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/monthly-reports", ListAsync)
            .RequirePermission(DocumentsPermissions.MonthlyReportsRead)
            .WithName("ListMonthlyReports");
        endpoints.MapGet("/monthly-reports/{reportId:guid}", PdfAsync)
            .RequirePermission(DocumentsPermissions.MonthlyReportsRead)
            .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetMonthlyReport");
    }

    private static async Task<Ok<IReadOnlyList<MonthlyReportListing>>> ListAsync(
        [FromServices] IMonthlyReportStore reports, CancellationToken cancellationToken) =>
        TypedResults.Ok(await reports.ListAsync(cancellationToken).ConfigureAwait(false));

    private static async Task<Results<FileContentHttpResult, ProblemHttpResult>> PdfAsync(
        Guid reportId, HttpResponse response, [FromServices] IMonthlyReportStore reports, CancellationToken cancellationToken)
    {
        if (await reports.FindByIdAsync(reportId, cancellationToken).ConfigureAwait(false) is not { } report)
        {
            return MonthlyReportIssuing.NotFound.ToProblem();
        }

        response.Headers.CacheControl = "no-store";
        var name = $"monthly-report-{report.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture)}.pdf";
        return TypedResults.File(report.Pdf, "application/pdf", name);
    }
}
