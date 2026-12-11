using System.Security.Cryptography;
using System.Text;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Notifications.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Notifications.Application;

/// <summary>
/// What a provider is given to name a message by, and gets back in its status report: the company and the message. It
/// is only trusted inside a report whose signature was verified.
/// </summary>
public static class MessageReference
{
    public static string Of(MessageDelivery delivery)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        return $"{delivery.TenantId.Value:N}.{delivery.Id.Value:N}";
    }

    public static (TenantId Company, MessageDeliveryId Message)? Read(string? reference)
    {
        var parts = reference?.Split('.') ?? [];
        return parts.Length == 2 && Guid.TryParseExact(parts[0], "N", out var company) && Guid.TryParseExact(parts[1], "N", out var message)
            ? (new TenantId(company), new MessageDeliveryId(message))
            : null;
    }
}

/// <summary>The signature of a status report (ADR-0049 §3): <c>sha256=</c> and the hex HMAC-SHA256 of the body.</summary>
public static class CallbackSignature
{
    /// <summary>A shorter secret is no secret: the callback stays closed.</summary>
    public const int MinSecretLength = 32;

    public static string Of(string secret, ReadOnlySpan<byte> body) =>
        "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));

    public static bool Matches(string secret, ReadOnlySpan<byte> body, string? given) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Of(secret, body)), Encoding.UTF8.GetBytes(given ?? string.Empty));
}

/// <summary>
/// Applies a provider's report to the message it names, in that company: delivered, or not delivered after all, which
/// then goes by e-mail like any message given up. A report repeated or late changes nothing.
/// </summary>
public sealed class MessageStatusReports(IServiceScopeFactory scopes)
{
    public async Task ApplyAsync(string? reference, bool delivered, CancellationToken cancellationToken)
    {
        if (MessageReference.Read(reference) is not { } named)
        {
            return;
        }

        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(named.Company);
        var store = scope.ServiceProvider.GetRequiredService<INotificationStore>();
        if (await store.FindMessageAsync(named.Message, cancellationToken).ConfigureAwait(false) is not { } message || !message.Report(delivered))
        {
            return;
        }

        if (!delivered)
        {
            await scope.ServiceProvider.GetRequiredService<PhoneFallback>().QueueAsync(message, cancellationToken).ConfigureAwait(false);
        }

        await store.SaveAsync(cancellationToken).ConfigureAwait(false);
    }
}
