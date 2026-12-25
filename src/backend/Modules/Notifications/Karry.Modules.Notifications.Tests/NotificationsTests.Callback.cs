using System.Net;
using System.Text;
using Karry.Modules.Notifications.Application;
using Karry.Modules.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Notifications.Tests;

/// <summary>A provider's delivery reports (US-P3-NOT-01 AC3, ADR-0049 §3).</summary>
public sealed partial class NotificationsTests
{
    [Fact]
    [Trait("Story", "US-P3-NOT-01")]
    [Trait("TestCase", "TC-P3-NOT-003")]
    public async Task Only_a_signed_report_moves_a_message_and_a_repeated_or_late_one_changes_nothing()
    {
        var (reference, tenant) = await SentMessageAsync("+21623000001");
        var delivered = $$"""{"reference":"{{reference}}","status":"delivered"}""";

        var unsigned = await ReportAsync(delivered, signature: null);
        var forged = await ReportAsync(delivered, CallbackSignature.Of(new string('x', 40), Encoding.UTF8.GetBytes(delivered)));
        var before = await MessageAsync(tenant);
        var signed = await ReportAsync(delivered);
        var late = await ReportAsync($$"""{"reference":"{{reference}}","status":"failed"}""");

        (unsigned, forged, signed, late).Should().Be((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.NoContent, HttpStatusCode.NoContent));
        before.Should().Be("Sent");
        (await MessageAsync(tenant)).Should().Be("Delivered");
    }

    [Fact]
    [Trait("Story", "US-P3-NOT-01")]
    public async Task A_message_reported_undelivered_fails_and_goes_by_email()
    {
        var (reference, tenant) = await SentMessageAsync("+21624000001");

        var answer = await ReportAsync($$"""{"reference":"{{reference}}","status":"failed"}""");
        var unknown = await ReportAsync("""{"reference":"not-ours","status":"failed"}""");

        (answer, unknown).Should().Be((HttpStatusCode.NoContent, HttpStatusCode.NoContent));
        (await MessageAsync(tenant)).Should().Be("Failed");
        (await StatusAsync($"SELECT count(*)::text FROM notifications.email_deliveries WHERE tenant_id = '{tenant}' AND kind = 'fallback'")).Should().Be("1");
    }

    private async Task<(string Reference, Guid Tenant)> SentMessageAsync(string number)
    {
        var (tenant, site, manager) = (await host.ProvisionAsync(), Guid.CreateVersion7(), Guid.CreateVersion7());
        host.People.Holders[("site-manager", site)] = [manager];
        host.People.Numbers[manager] = number;
        await host.PublishAsync(tenant, new Notice(Guid.CreateVersion7(), NoticeTypes.TankVariance, new Dictionary<string, string>(), "/assets/integrity", site));
        await host.Services.GetRequiredService<DeliverPhoneMessages>().RunAtAsync(DateTimeOffset.UtcNow.AddMinutes(1), Ct);
        return (host.Phones.Received.Single(m => m.Number == number).Reference, tenant);
    }

    private Task<string> MessageAsync(Guid tenant) => StatusAsync($"SELECT status FROM notifications.message_deliveries WHERE tenant_id = '{tenant}'");

    private Task<HttpStatusCode> ReportAsync(string body) =>
        ReportAsync(body, CallbackSignature.Of(NotificationsHost.CallbackSecret, Encoding.UTF8.GetBytes(body)));

    private async Task<HttpStatusCode> ReportAsync(string body, string? signature)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/notifications/messaging/status") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (signature is not null)
        {
            request.Headers.Add("X-Karry-Signature", signature);
        }

        using var response = await host.Client.SendAsync(request, Ct);
        return response.StatusCode;
    }
}
