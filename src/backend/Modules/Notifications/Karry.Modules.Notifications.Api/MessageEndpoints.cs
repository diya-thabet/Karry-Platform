using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Notifications.Application;
using Karry.Modules.Notifications.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Karry.Modules.Notifications.Api;

/// <summary>
/// The company's phone messages and what became of each (US-P3-NOT-01 AC3): for the administrators who answer for the
/// alerts. The latest ones only; they are deleted after 90 days. A message carries no number and no value.
/// </summary>
internal static class MessageEndpoints
{
    private const int Shown = 100;

    public static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/messages", ListAsync)
            .RequirePermission(NotificationsPermissions.RulesManage)
            .WithName("ListPhoneMessages");

    private static async Task<Ok<IReadOnlyList<PhoneMessageResponse>>> ListAsync(
        [FromServices] INotificationStore store, CancellationToken cancellationToken)
    {
        var messages = await store.RecentMessagesAsync(Shown, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok<IReadOnlyList<PhoneMessageResponse>>([.. messages.Select(PhoneMessageResponse.From)]);
    }
}

/// <summary>
/// One message: to whom, by which channel, its words and where it stands (<c>pending</c>, <c>sent</c> or
/// <c>failed</c>), with the code of the last failure.
/// </summary>
public sealed record PhoneMessageResponse
{
    public required Guid Id { get; init; }

    public required Guid RecipientId { get; init; }

    public required string Channel { get; init; }

    public required string Text { get; init; }

    public required string Status { get; init; }

    public string? Error { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public static PhoneMessageResponse From(MessageDelivery message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return new PhoneMessageResponse
        {
            Id = message.Id.Value,
            RecipientId = message.RecipientId,
            Channel = message.Channel,
            Text = message.Text,
            Status = message.Status.ToString().ToLowerInvariant(),
            Error = message.LastError,
            CreatedAt = message.CreatedAt,
        };
    }
}
