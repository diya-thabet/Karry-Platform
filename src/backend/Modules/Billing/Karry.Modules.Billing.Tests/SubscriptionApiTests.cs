using System.Net;
using System.Text.Json;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Billing.Application;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using static Karry.Modules.Billing.Tests.BillingCalls;

namespace Karry.Modules.Billing.Tests;

/// <summary>
/// Subscriptions over HTTP (US-P1-BIL-02, US-P1-TEN-01 AC1): a provisioned tenant starts a trial, operators move its
/// state and record invoices in the tenant's ledger, the lifecycle job applies the time rules, and the tenant sees
/// its own subscription only.
/// </summary>
[Trait("Story", "US-P1-BIL-02")]
public sealed class SubscriptionApiTests(BillingHost host) : IClassFixture<BillingHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Story", "US-P1-TEN-01")]
    public async Task A_provisioned_tenant_starts_a_30_day_trial_of_Professional_recorded_in_its_ledger()
    {
        var tenant = await host.ProvisionAsync();

        var subscription = await Json(await host.OperatorAsync(ApiCall.Get($"/api/v1/billing/tenants/{tenant}/subscription")));

        subscription.GetProperty("status").GetString().Should().Be("trial");
        subscription.GetProperty("planCode").GetString().Should().Be("professional");
        subscription.GetProperty("sites").GetInt32().Should().Be(1);
        subscription.GetProperty("trialEndsAt").GetDateTimeOffset().Should().Be(subscription.GetProperty("statusSince").GetDateTimeOffset().AddDays(30));
        (await LedgerCountAsync(tenant, "billing.subscription_started.v1")).Should().Be(1);

        await host.DispatchAsync();
        (await host.CountAsync($"SELECT count(*) FROM billing.subscriptions WHERE tenant_id = '{tenant}'")).Should().Be(1, "a second delivery keeps the one subscription");
    }

    [Fact]
    public async Task Operators_move_the_state_through_the_table_only()
    {
        var tenant = await host.ProvisionAsync();

        (await StatusAsync(await host.ActAsync(tenant, "activate"))).Should().Be("active");
        (await StatusAsync(await host.ActAsync(tenant, "missed-payment"))).Should().Be("past_due");

        var refused = await host.ActAsync(tenant, "activate");
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await Json(refused)).GetProperty("code").GetString().Should().Be("billing.transition_invalid");
        (await host.ActAsync(tenant, "teleport")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await LedgerCountAsync(tenant, "billing.subscription_status_changed.v1")).Should().Be(2);
    }

    [Fact]
    public async Task Paying_an_invoice_brings_a_past_due_subscription_back_in_the_same_change()
    {
        var tenant = await host.ProvisionAsync();
        await host.ActAsync(tenant, "activate");
        await host.ActAsync(tenant, "missed-payment");

        var recorded = await host.OperatorAsync(ApiCall.Post($"/api/v1/billing/tenants/{tenant}/invoices", new { number = "K-2026-001", amount = 590.00m, currency = "EUR", issuedOn = "2026-10-01", dueOn = "2026-10-31" }));
        recorded.StatusCode.Should().Be(HttpStatusCode.OK);
        var invoice = (await Json(recorded)).GetProperty("id").GetGuid();

        var duplicate = await host.OperatorAsync(ApiCall.Post($"/api/v1/billing/tenants/{tenant}/invoices", new { number = "K-2026-001", amount = 10m, currency = "EUR", issuedOn = "2026-10-01", dueOn = "2026-10-31" }));
        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var paid = await host.OperatorAsync(ApiCall.Post($"/api/v1/billing/tenants/{tenant}/invoices/{invoice}/payment", new { paidOn = "2026-10-20" }));
        paid.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(paid)).GetProperty("paidOn").GetString().Should().Be("2026-10-20");
        (await Status(tenant)).Should().Be("active");

        var invoices = await Json(await host.OperatorAsync(ApiCall.Get($"/api/v1/billing/tenants/{tenant}/invoices")));
        invoices.GetProperty("items").EnumerateArray().Single().GetProperty("amount").GetDecimal().Should().Be(590.00m);
        (await LedgerCountAsync(tenant, "billing.invoice_paid.v1")).Should().Be(1);
    }

    [Fact]
    public async Task The_lifecycle_job_expires_a_trial_that_ended()
    {
        var tenant = await host.ProvisionAsync();

        host.Clock.Advance(TimeSpan.FromDays(31));
        var run = await host.Services.GetRequiredService<AdvanceSubscriptions>().RunAsync(Ct);

        run.Failed.Should().Be(0);
        run.Changed.Should().BeGreaterThanOrEqualTo(1);
        (await Status(tenant)).Should().Be("expired");
        (await host.Services.GetRequiredService<AdvanceSubscriptions>().RunAsync(Ct)).Changed.Should().Be(0, "nothing more is due");
    }

    [Fact]
    public async Task Terms_change_with_a_plan_version_and_unknown_plans_are_refused()
    {
        var tenant = await host.ProvisionAsync();

        var changed = await host.OperatorAsync(ApiCall.Put($"/api/v1/billing/tenants/{tenant}/subscription", new { planCode = "business", period = "annual", sites = 3, extraAssets = 10, addOns = new Dictionary<string, int> { ["telematics"] = 1 } }));

        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await Json(changed);
        body.GetProperty("planCode").GetString().Should().Be("business");
        body.GetProperty("period").GetString().Should().Be("annual");
        body.GetProperty("sites").GetInt32().Should().Be(3);
        (await LedgerCountAsync(tenant, "billing.subscription_terms_changed.v1")).Should().Be(1);

        var unknown = await host.OperatorAsync(ApiCall.Put($"/api/v1/billing/tenants/{tenant}/subscription", new { planCode = "platinum", period = "monthly", sites = 1, extraAssets = 0 }));
        (await Json(unknown)).GetProperty("code").GetString().Should().Be("billing.plan_unknown");
    }

    [Fact]
    public async Task A_tenant_sees_its_own_subscription_and_operators_address_only_existing_tenants()
    {
        var tenant = await host.ProvisionAsync();

        var own = await host.SendAsync(ApiCall.Get("/api/v1/billing/subscription") with { Token = TestTokens.ForTenant(tenant) });
        own.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(own)).GetProperty("status").GetString().Should().Be("trial");
        (await host.SendAsync(ApiCall.Get("/api/v1/billing/invoices") with { Token = TestTokens.ForTenant(tenant) })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await host.SendAsync(ApiCall.Get($"/api/v1/billing/tenants/{tenant}/subscription") with { Token = TestTokens.ForTenant(tenant) }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "a tenant user is not an operator");
        var missing = await host.OperatorAsync(ApiCall.Get($"/api/v1/billing/tenants/{Guid.CreateVersion7()}/subscription"));
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Json(missing)).GetProperty("code").GetString().Should().Be("billing.tenant_not_found");
    }

    [Fact]
    [Trait("Story", "US-P1-BIL-03")]
    [Trait("TestCase", "TC-P1-BIL-003")]
    public async Task Moving_a_tenant_from_Professional_to_Starter_locks_its_maintenance_features_at_once()
    {
        var tenant = await host.ProvisionAsync();
        var token = TestTokens.ForTenant(tenant);

        (await host.SendAsync(ApiCall.Get("/api/v1/probe/work-orders") with { Token = token })).StatusCode.Should().Be(HttpStatusCode.OK, "the trial is Professional");
        var before = await Json(await host.SendAsync(ApiCall.Get("/api/v1/billing/entitlements") with { Token = token }));
        before.GetProperty("planCode").GetString().Should().Be("professional");
        before.GetProperty("features").EnumerateArray().Select(f => f.GetString()).Should().Contain("maintenance");
        before.GetProperty("limits").GetProperty("office-users").GetInt64().Should().Be(15);

        (await host.OperatorAsync(ApiCall.Put($"/api/v1/billing/tenants/{tenant}/subscription", new { planCode = "starter", period = "monthly", sites = 2, extraAssets = 5 }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var locked = await host.SendAsync(ApiCall.Get("/api/v1/probe/work-orders") with { Token = token });
        locked.StatusCode.Should().Be(HttpStatusCode.Forbidden, "the cache is forgotten on the instance that made the change");
        var problem = await locked.Content.ReadAsStringAsync(Ct);
        problem.Should().Contain("billing.feature_not_in_plan").And.Contain("maintenance").And.NotContain("WO-1", "no data in the refusal");

        var after = await Json(await host.SendAsync(ApiCall.Get("/api/v1/billing/entitlements") with { Token = token }));
        after.GetProperty("planCode").GetString().Should().Be("starter");
        after.GetProperty("limits").GetProperty("assets-per-site").GetInt64().Should().Be((20 * 2) + 5, "the tenant-wide total");
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task Terms_changed_from_an_old_version_are_refused_and_the_newer_change_is_kept()
    {
        // Hardening plan H-C1: two operators opened the same subscription; the second to save must not overwrite the first.
        var tenant = await host.ProvisionAsync();
        var opened = await host.OperatorAsync(ApiCall.Get($"/api/v1/billing/tenants/{tenant}/subscription"));
        var version = opened.Headers.ETag!.Tag;
        (await Json(opened)).GetProperty("version").GetString().Should().Be(version, "body and header carry the same version");

        var first = await host.OperatorAsync(ApiCall.Put($"/api/v1/billing/tenants/{tenant}/subscription", Terms(sites: 3)) with { IfMatch = version });
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        first.Headers.ETag!.Tag.Should().NotBe(version);

        var second = await host.OperatorAsync(ApiCall.Put($"/api/v1/billing/tenants/{tenant}/subscription", Terms(sites: 5)) with { IfMatch = version });
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Json(second)).GetProperty("code").GetString().Should().Be("request.version_conflict");

        (await Json(await host.OperatorAsync(ApiCall.Get($"/api/v1/billing/tenants/{tenant}/subscription")))).GetProperty("sites").GetInt32().Should().Be(3);
        (await LedgerCountAsync(tenant, "billing.subscription_terms_changed.v1")).Should().Be(1, "the refused change left no trace");
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task Actions_at_the_same_moment_answer_200_409_or_422_never_500()
    {
        // The subscription always had a row version, but nobody caught its conflict: two operator actions at once
        // (or an action during the hourly run) answered 500.
        // A 200 must also report what was saved: one version is one state, whoever answers it.
        var tenant = await host.ProvisionAsync();
        var activated = await host.ActAsync(tenant, "activate");
        activated.StatusCode.Should().Be(HttpStatusCode.OK);
        var states = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal) { [activated.Headers.ETag!.Tag] = ["active"] };

        var actions = await Task.WhenAll(Enumerable.Range(0, 8).Select(n => host.ActAsync(tenant, n % 2 == 0 ? "missed-payment" : "payment")));

        // 422: the move is not allowed from the state that request loaded (a missed payment on a PastDue subscription).
        actions.Should().OnlyContain(a => a.StatusCode == HttpStatusCode.OK || a.StatusCode == HttpStatusCode.Conflict || a.StatusCode == HttpStatusCode.UnprocessableEntity);
        foreach (var action in actions.Where(a => a.StatusCode != HttpStatusCode.UnprocessableEntity))
        {
            var body = await Json(action);
            if (action.StatusCode == HttpStatusCode.Conflict)
            {
                body.GetProperty("code").GetString().Should().Be("request.version_conflict");
                continue;
            }

            var version = body.GetProperty("version").GetString()!;
            states.TryAdd(version, []);
            states[version].Add(body.GetProperty("status").GetString()!);
        }

        states.Should().OnlyContain(s => s.Value.Count == 1, "a 200 for a save that was refused would report a state no version has");
    }

    [Fact]
    [Trait("Story", "P1.18a")]
    public async Task The_lifecycle_run_never_overwrites_a_payment_recorded_after_it_loaded_the_subscription()
    {
        // The run loaded a PastDue subscription and would restrict it; meanwhile an operator recorded the payment. The
        // run's save is refused (false, not an exception) and the company stays Active.
        var tenant = await host.ProvisionAsync();
        (await host.ActAsync(tenant, "activate")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await host.ActAsync(tenant, "missed-payment")).StatusCode.Should().Be(HttpStatusCode.OK);
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        var store = scope.ServiceProvider.GetRequiredService<ISubscriptionStore>();
        var stale = (await store.FindAsync(Ct))!;

        (await host.ActAsync(tenant, "payment")).StatusCode.Should().Be(HttpStatusCode.OK);

        var later = new FakeTimeProvider(host.Clock.GetUtcNow().AddDays(20));
        stale.Advance(later).Should().BeTrue("from what it loaded, the run would restrict the company");
        (await store.TrySaveAsync(Ct)).Should().BeFalse();
        (await Status(tenant)).Should().Be("active");
    }

    [Theory]
    [Trait("Story", "P1.18a")]
    [InlineData("4711")]
    [InlineData("\"abc\"")]
    public async Task A_malformed_if_match_is_refused(string ifMatch)
    {
        var tenant = await host.ProvisionAsync();

        var response = await host.OperatorAsync(ApiCall.Put($"/api/v1/billing/tenants/{tenant}/subscription", Terms(sites: 3)) with { IfMatch = ifMatch });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(response)).GetProperty("code").GetString().Should().Be("request.if_match_invalid");
    }

    [Fact]
    [Trait("Story", "US-P4-GRW-01")]
    [Trait("TestCase", "TC-P4-GRW-001")]
    public async Task A_Starter_company_asks_for_maintenance_once_and_an_operator_sees_and_closes_the_request()
    {
        var tenant = await host.ProvisionAsync();
        var token = TestTokens.ForTenant(tenant);
        (await AskAsync(tenant, Maintenance)).StatusCode.Should().Be(HttpStatusCode.Conflict, "the Professional trial already includes it");
        await host.OperatorAsync(ApiCall.Put($"/api/v1/billing/tenants/{tenant}/subscription", new { planCode = "starter", period = "monthly", sites = 1, extraAssets = 0 }));

        var first = await Json(await AskAsync(tenant, Maintenance));
        var again = await Json(await AskAsync(tenant, Maintenance));

        again.GetProperty("id").GetGuid().Should().Be(first.GetProperty("id").GetGuid(), "one open request per feature");
        (await AskAsync(tenant, new { feature = "teleport" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await LedgerCountAsync(tenant, "billing.upgrade_requested.v1")).Should().Be(1);
        (await LeadsOfAsync(tenant)).Should().ContainSingle();
        (await host.SendAsync(ApiCall.Get("/api/v1/billing/upgrade-leads") with { Token = token })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var close = $"/api/v1/billing/tenants/{tenant}/upgrade-requests/{first.GetProperty("id").GetGuid()}/close";
        var closed = await host.OperatorAsync(ApiCall.Post(close, new { }));

        closed.StatusCode.Should().Be(HttpStatusCode.OK, await closed.Content.ReadAsStringAsync(Ct));
        (await LeadsOfAsync(tenant)).Should().BeEmpty();
        var mine = await Json(await host.SendAsync(ApiCall.Get("/api/v1/billing/upgrade-requests") with { Token = token }));
        mine.GetProperty("items")[0].GetProperty("closedAt").ValueKind.Should().Be(JsonValueKind.String);
        (await Json(await AskAsync(tenant, Maintenance))).GetProperty("id").GetGuid()
            .Should().NotBe(first.GetProperty("id").GetGuid(), "a closed request does not block a new one");
    }

    private static readonly object Maintenance = new { feature = "maintenance" };

    private Task<HttpResponseMessage> AskAsync(Guid tenant, object body) =>
        host.SendAsync(ApiCall.Post("/api/v1/billing/upgrade-requests", body) with { Token = TestTokens.ForTenant(tenant) });

    private async Task<IReadOnlyList<JsonElement>> LeadsOfAsync(Guid tenant) =>
        [.. (await Json(await host.OperatorAsync(ApiCall.Get("/api/v1/billing/upgrade-leads")))).GetProperty("items").EnumerateArray()
            .Where(lead => lead.GetProperty("tenantId").GetGuid() == tenant)];

    private static object Terms(int sites) => new { planCode = "business", period = "annual", sites, extraAssets = 0 };

    private async Task<string?> Status(Guid tenant) => await StatusAsync(await host.OperatorAsync(ApiCall.Get($"/api/v1/billing/tenants/{tenant}/subscription")));

    /// <summary>The state a subscription answer reports.</summary>
    private static async Task<string?> StatusAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await Json(response)).GetProperty("status").GetString();
    }

    private Task<long> LedgerCountAsync(Guid tenant, string type) =>
        host.CountAsync($"SELECT count(*) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = '{type}'");
}
