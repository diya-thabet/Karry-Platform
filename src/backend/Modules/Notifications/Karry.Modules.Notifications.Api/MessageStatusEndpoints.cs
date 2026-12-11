using System.Text.Json;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Notifications.Application;
using Karry.Modules.Notifications.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace Karry.Modules.Notifications.Api;

/// <summary>
/// Where a message provider reports what became of a message (ADR-0049 §3). Public, as the provider has no account: the
/// signature of the body with the shared secret is the credential (TC-P3-NOT-003), and with no secret set the address
/// answers 404. A report only moves a message already sent to delivered or failed.
/// </summary>
internal static class MessageStatusEndpoints
{
    public const string SignatureHeader = "X-Karry-Signature";

    private const int MaxBody = 1024;

    public static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/messaging/status", ReportAsync)
            .AllowAnonymous()
            .AllowWithoutTenant()
            .Accepts<MessageStatusReport>("application/json")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("ReportMessageStatus");

    private static async Task<Results<NoContent, StatusCodeHttpResult>> ReportAsync(
        HttpRequest request, [FromServices] IOptions<MessagingOptions> options, [FromServices] MessageStatusReports reports, CancellationToken cancellationToken)
    {
        var secret = options.Value.CallbackSecret;
        if (secret is not { Length: >= CallbackSignature.MinSecretLength })
        {
            return TypedResults.StatusCode(StatusCodes.Status404NotFound);
        }

        // The signature is over the bytes received, so they are read before anything is made of them.
        var buffer = new byte[MaxBody + 1];
        var length = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        if (length > MaxBody || !CallbackSignature.Matches(secret, buffer.AsSpan(0, length), request.Headers[SignatureHeader]))
        {
            return TypedResults.StatusCode(StatusCodes.Status401Unauthorized);
        }

        if (Read(buffer.AsSpan(0, length)) is { Status: "delivered" or "failed" } report)
        {
            await reports.ApplyAsync(report.Reference, report.Status == "delivered", cancellationToken).ConfigureAwait(false);
        }

        return TypedResults.NoContent();
    }

    private static MessageStatusReport? Read(ReadOnlySpan<byte> body)
    {
        try
        {
            return JsonSerializer.Deserialize<MessageStatusReport>(body, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>A provider's report: the reference it was given with the message, and <c>delivered</c> or <c>failed</c>.</summary>
public sealed record MessageStatusReport(string? Reference, string? Status);
