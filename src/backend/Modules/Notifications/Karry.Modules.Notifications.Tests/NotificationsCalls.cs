using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Notifications.Contracts;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Notifications.Tests;

/// <summary>One request of a person of a company.</summary>
internal sealed record PersonCall(Guid Tenant, string Subject, HttpMethod Method, string Path)
{
    /// <summary>The tag of the page they already have.</summary>
    public string? IfNoneMatch { get; init; }
}

/// <summary>What the suites ask of the host: a company, a notice from another module, and what a person reads.</summary>
internal static class NotificationsCalls
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A module handing over a notice in its own transaction, as the outbox dispatch does (ADR-0039 §1).</summary>
    public static async Task PublishAsync(this NotificationsHost host, Guid tenant, Notice notice)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        await using var connection = new NpgsqlConnection(host.Database.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await scope.ServiceProvider.GetRequiredService<INotices>().PublishAsync(connection, transaction, notice, Ct);
        await transaction.CommitAsync(Ct);
    }

    public static async Task<JsonElement> MineAsync(this NotificationsHost host, Guid tenant, string subject, string query = "")
    {
        using var response = await host.SendAsync(new(tenant, subject, HttpMethod.Get, $"/api/v1/notifications/mine{query}"));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await response.JsonAsync(Ct);
    }

    public static async Task<HttpResponseMessage> SendAsync(this NotificationsHost host, PersonCall call)
    {
        using var request = new HttpRequestMessage(call.Method, call.Path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.ForTenant(call.Tenant, call.Subject));
        if (call.IfNoneMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", call.IfNoneMatch);
        }

        return await host.Client.SendAsync(request, Ct);
    }

    /// <summary>A new company.</summary>
    public static async Task<Guid> ProvisionAsync(this NotificationsHost host)
    {
        var slug = $"n-{Guid.NewGuid():N}"[..20];
        using var response = await host.Client.SendAsync(
            ApiCall.Post("/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" }) with { Token = TestTokens.ForPlatformOperator() }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.JsonAsync(Ct)).GetProperty("id").GetGuid();
    }
}
