using System.Net;
using Karry.Modules.Billing.Application;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using static Karry.Modules.Billing.Tests.BillingCalls;

namespace Karry.Modules.Billing.Tests;

/// <summary>
/// The subscription state over HTTP (US-P1-BIL-05): unpaid days restrict office work then everything, payment brings
/// it back at once, and an ended subscription leaves only billing and the person's own account.
/// </summary>
[Trait("Story", "US-P1-BIL-05")]
public sealed class SubscriptionStateApiTests(BillingHost host) : IClassFixture<BillingHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("TestCase", "TC-P1-BIL-005")]
    public async Task Restricted_keeps_reads_and_field_capture_suspended_stops_field_capture_and_payment_lifts_both()
    {
        var tenant = await host.ProvisionAsync();
        var token = TestTokens.ForTenant(tenant);
        await ActAsync(tenant, "activate");
        await ActAsync(tenant, "missed-payment");

        await AfterDaysAsync(15);
        (await StatusAsync(token)).Should().Be("restricted");
        await RefusedAsync(await host.SendAsync(ApiCall.Post("/api/v1/probe/assets", new { }) with { Token = token }), "billing.subscription_restricted", "restricted");
        (await host.SendAsync(ApiCall.Post("/api/v1/probe/field-readings", new { }) with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK, "field sync is accepted");
        (await host.SendAsync(ApiCall.Get("/api/v1/probe/work-orders") with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK, "office reads stay");
        (await host.SendAsync(ApiCall.Get("/api/v1/billing/invoices") with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK);

        await AfterDaysAsync(16);
        (await StatusAsync(token)).Should().Be("suspended");
        await RefusedAsync(await host.SendAsync(ApiCall.Post("/api/v1/probe/field-readings", new { }) with { Token = token }), "billing.subscription_suspended", "suspended");
        (await host.SendAsync(ApiCall.Get("/api/v1/probe/work-orders") with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK, "everything is still readable");

        var invoice = await Json(await host.OperatorAsync(ApiCall.Post($"/api/v1/billing/tenants/{tenant}/invoices", new { number = $"K-{Guid.NewGuid():N}"[..20], amount = 590m, currency = "EUR", issuedOn = "2026-10-01", dueOn = "2026-10-31" })));
        (await host.OperatorAsync(ApiCall.Post($"/api/v1/billing/tenants/{tenant}/invoices/{invoice.GetProperty("id").GetGuid()}/payment", new { paidOn = "2026-11-20" }))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await StatusAsync(token)).Should().Be("active", "the payment forgets the cached state at once");
        (await host.SendAsync(ApiCall.Post("/api/v1/probe/assets", new { }) with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await host.SendAsync(ApiCall.Post("/api/v1/probe/field-readings", new { }) with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_ended_subscription_leaves_billing_and_the_person_s_own_account_only()
    {
        var tenant = await host.ProvisionAsync();
        var token = TestTokens.ForTenant(tenant);
        await ActAsync(tenant, "activate");
        await ActAsync(tenant, "cancel");

        (await StatusAsync(token)).Should().Be("cancelled");
        await RefusedAsync(await host.SendAsync(ApiCall.Get("/api/v1/probe/work-orders") with { Token = token }), "billing.subscription_inactive", "cancelled");
        await RefusedAsync(await host.SendAsync(ApiCall.Post("/api/v1/probe/field-readings", new { }) with { Token = token }), "billing.subscription_inactive", "cancelled");
        (await host.SendAsync(ApiCall.Get("/api/v1/billing/subscription") with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await host.SendAsync(ApiCall.Get("/api/v1/billing/usage") with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await host.SendAsync(ApiCall.Get("/api/v1/tenancy/current") with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK, "the apps still start");
        (await host.OperatorAsync(ApiCall.Get($"/api/v1/billing/tenants/{tenant}/subscription"))).StatusCode.Should().Be(HttpStatusCode.OK, "operators are not subject to it");
    }

    private async Task AfterDaysAsync(int days)
    {
        host.Clock.Advance(TimeSpan.FromDays(days));
        (await host.Services.GetRequiredService<AdvanceSubscriptions>().RunAsync(Ct)).Failed.Should().Be(0);
    }

    private static async Task RefusedAsync(HttpResponseMessage response, string code, string state)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var problem = await Json(response);
        problem.GetProperty("code").GetString().Should().Be(code);
        problem.GetProperty("subscriptionStatus").GetString().Should().Be(state);
    }

    private async Task<string?> StatusAsync(string token) =>
        (await Json(await host.SendAsync(ApiCall.Get("/api/v1/billing/entitlements") with { Token = token }))).GetProperty("status").GetString();

    private async Task ActAsync(Guid tenant, string action) => (await host.ActAsync(tenant, action)).StatusCode.Should().Be(HttpStatusCode.OK);
}
