using System.Security.Claims;
using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Tenancy.Application;
using Karry.Modules.Tenancy.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Tenancy.Api;

/// <summary>Help and feedback (US-P3-OPS-02): every person of a company may write to support.</summary>
internal static class FeedbackEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/feedback", SendAsync)
            .AllowAnyTenantMember()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("SendFeedback");

    private static async Task<Results<NoContent, ProblemHttpResult>> SendAsync(
        FeedbackRequest request, ClaimsPrincipal user, [FromServices] Feedbacks feedbacks, CancellationToken cancellationToken)
    {
        var context = new FeedbackContext(request.Page, request.Reference, request.AppVersion, request.Device);
        var result = await feedbacks.SendAsync(new NewFeedback(request.Message, context, user.FindFirstValue("email")), cancellationToken)
            .ConfigureAwait(false);
        return result.IsSuccess ? TypedResults.NoContent() : result.Error.ToProblem();
    }
}

/// <summary>
/// A message to support: the words, the screen, the support reference of the last error, the app's version, and the
/// device only when the person ticks the box.
/// </summary>
public sealed record FeedbackRequest(string Message, string? Page, string? Reference, string? AppVersion, string? Device);
