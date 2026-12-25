using System.Net;
using System.Text.Json;
using Karry.BuildingBlocks.Outbox;
using Karry.Modules.Tenancy.Infrastructure;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Billing.Tests;

/// <summary>What the API suites of the module do with their host: requests, companies and operator actions.</summary>
internal static class BillingCalls
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static Task<HttpResponseMessage> SendAsync(this BillingHost host, ApiCall call) => host.Client.SendAsync(call, Ct);

    /// <summary>Sent by a platform operator.</summary>
    public static Task<HttpResponseMessage> OperatorAsync(this BillingHost host, ApiCall call) => host.SendAsync(call with { Token = TestTokens.ForPlatformOperator() });

    /// <summary>An operator's action on a company's subscription: activate, missed-payment, payment or cancel.</summary>
    public static Task<HttpResponseMessage> ActAsync(this BillingHost host, Guid tenant, string action) =>
        host.OperatorAsync(ApiCall.Post($"/api/v1/billing/tenants/{tenant}/subscription/actions", new { action }));

    /// <summary>A new company, its trial started from Tenancy's outbox.</summary>
    public static async Task<Guid> ProvisionAsync(this BillingHost host)
    {
        var slug = $"b-{Guid.NewGuid():N}"[..20];
        var response = await host.OperatorAsync(ApiCall.Post("/api/v1/tenancy/tenants", new { slug, name = $"Carrière {slug}" }));
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var id = (await Json(response)).GetProperty("id").GetGuid();
        await host.DispatchAsync();
        return id;
    }

    public static async Task DispatchAsync(this BillingHost host)
    {
        var dispatcher = host.Services.GetRequiredService<OutboxDispatcher<TenancyDbContext>>();
        await dispatcher.DispatchPendingAsync(100, Ct);
        (await dispatcher.PendingAsync(Ct)).Should().Be(0, "every provisioning subscriber succeeds");
    }

    public static async Task<long> CountAsync(this BillingHost host, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    public static Task<JsonElement> Json(HttpResponseMessage response) => response.JsonAsync(Ct);
}
