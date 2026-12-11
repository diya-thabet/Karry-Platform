using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Messaging;
using Karry.BuildingBlocks.Outbox;
using Karry.Modules.Tenancy.Infrastructure;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Tenancy.Tests;

/// <summary>The mail the host would have sent.</summary>
public sealed class RecordingMail : IEmailSender
{
    public ConcurrentQueue<EmailMessage> Sent { get; } = new();

    public Task<EmailOutcome> SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        Sent.Enqueue(message);
        return Task.FromResult(EmailOutcome.Sent);
    }
}

/// <summary>Help and feedback (US-P3-OPS-02).</summary>
[Trait("Story", "US-P3-OPS-02")]
public sealed class FeedbackApiTests(TenancyHost host) : IClassFixture<TenancyHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("TestCase", "TC-P3-OPS-004")]
    public async Task A_message_reaches_support_with_the_reference_of_the_error_and_no_device_unless_shared()
    {
        var tenant = await ProvisionAsync("help-one");

        var status = await SendAsync(tenant, "person-1", new { message = "The ticket page stays empty. Aïcha", page = "/weighbridge", reference = "trace-abc-123", appVersion = "1.4.0" });
        await host.Services.GetRequiredService<OutboxDispatcher<TenancyDbContext>>().DispatchPendingAsync(int.MaxValue, Ct);

        status.Should().Be(HttpStatusCode.NoContent);
        var mail = host.Mail.Sent.Single(m => m.Text.Contains("ticket page", StringComparison.Ordinal));
        mail.To.Should().Be(TenancyHost.SupportInbox);
        mail.Text.Should().Contain("Support reference: trace-abc-123").And.Contain("Screen: /weighbridge")
            .And.Contain("App version: 1.4.0").And.Contain("Device: not shared");
        (await ScalarAsync($"SELECT count(*)::text FROM tenancy.feedback WHERE tenant_id = '{tenant}' AND delivered_at IS NOT NULL")).Should().Be("1");
        (await ScalarAsync($"SELECT string_agg(payload, '') FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'tenancy.feedback_sent.v1'"))
            .Should().NotContain("Aïcha", "the ledger keeps that a message was sent, never its words");
    }

    [Fact]
    public async Task An_empty_message_is_refused_and_a_person_cannot_flood_support()
    {
        var tenant = await ProvisionAsync("help-two");

        var empty = await SendAsync(tenant, "person-2", new { message = "   " });
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i <= Application.Feedbacks.PerHour; i++)
        {
            statuses.Add(await SendAsync(tenant, "person-2", new { message = $"Message {i}" }));
        }

        empty.Should().Be(HttpStatusCode.BadRequest);
        statuses.Take(Application.Feedbacks.PerHour).Should().OnlyContain(s => s == HttpStatusCode.NoContent);
        statuses[^1].Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    private async Task<Guid> ProvisionAsync(string slug)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/tenancy/tenants") { Content = JsonContent.Create(new { slug, name = slug }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.ForPlatformOperator());
        request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        using var response = await host.Client.SendAsync(request, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private async Task<HttpStatusCode> SendAsync(Guid tenant, string subject, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/tenancy/feedback") { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.ForTenant(tenant, subject));
        using var response = await host.Client.SendAsync(request, Ct);
        return response.StatusCode;
    }

    private async Task<string> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }
}
