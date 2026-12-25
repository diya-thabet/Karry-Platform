using System.Net;
using System.Text.Json;
using Karry.Modules.Verification.Contracts;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using static Karry.Modules.Verification.Tests.VerificationCalls;
using static Karry.Modules.Verification.Tests.VerificationRecords;

namespace Karry.Modules.Verification.Tests;

/// <summary>
/// Review policies (US-P2-VER-05, ADR-0037 §5): versioned and ledgered, published by a company administrator with a
/// recent sign-in; every item keeps the version it started under; auto-approval is an action of the policy, naming who
/// published it.
/// </summary>
[Trait("Story", "US-P2-VER-05")]
public sealed class ReviewPoliciesTests(VerificationHost host) : IClassFixture<VerificationHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The terms of a version to publish: the defaults, but for what a test sets.</summary>
    private sealed record Terms
    {
        public bool AutoApprove { get; init; }

        public decimal FourEyesHours { get; init; } = 2m;

        public decimal FourEyesShare { get; init; } = 0.05m;

        public int SlaHours { get; init; } = 24;

        public string EscalateTo { get; init; } = "site-manager";

        public DateTimeOffset? EffectiveFrom { get; init; }
    }

    [Fact]
    public async Task A_company_reviews_by_the_defaults_until_an_administrator_publishes_a_version_with_a_recent_sign_in()
    {
        var tenant = await host.ProvisionAsync();

        var types = await PoliciesAsync(tenant);
        types.Select(p => p.GetProperty("recordType").GetString()).Should().Equal(ReviewRecordTypes.ShiftEntry, ReviewRecordTypes.ScaleTicket);
        var defaults = types[0];
        using var notRecent = await host.SendAsync(Publish(tenant, new Terms()) with { Token = TestTokens.ForTenant(tenant, "admin-1") });
        using var controller = await host.SendAsync(Publish(tenant, new Terms()) with { Token = Recent(tenant, VerificationHost.Controller) });
        using var invalid = await host.SendAsync(Publish(tenant, new Terms { SlaHours = 0 }));
        using var badRole = await host.SendAsync(Publish(tenant, new Terms { EscalateTo = "operator" }));
        using var backdated = await host.SendAsync(Publish(tenant, new Terms { EffectiveFrom = DateTimeOffset.UtcNow.AddDays(-1) }));
        using var unknown = await host.SendAsync(Publish(tenant, new Terms()) with { Path = $"{Policies}/weighbridge.ticket" });
        using var published = await host.SendAsync(Publish(tenant, new Terms { SlaHours = 12 }));

        (defaults.GetProperty("recordType").GetString(), defaults.GetProperty("current").GetProperty("version").GetInt32(), defaults.GetProperty("current").GetProperty("slaHours").GetInt32())
            .Should().Be((ReviewRecordTypes.ShiftEntry, 0, 24));
        notRecent.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        controller.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeOf(invalid)).Should().Be("verification.policy_invalid");
        (await CodeOf(badRole)).Should().Be("verification.policy_invalid");
        (await CodeOf(backdated)).Should().Be("verification.policy_backdated");
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Json(published)).GetProperty("version").GetInt32().Should().Be(1);
        var current = (await PoliciesAsync(tenant))[0];
        (current.GetProperty("current").GetProperty("version").GetInt32(), current.GetProperty("current").GetProperty("publishedBy").GetString()).Should().Be((1, "admin-1"));
        (await host.RowsAsync($"SELECT payload::jsonb->>'slaHours' FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'verification.review_policy_published.v1'"))
            .Should().Equal("12");
    }

    [Fact]
    [Trait("TestCase", "TC-P2-VER-006")]
    public async Task An_auto_approving_policy_approves_unflagged_entries_as_itself_naming_who_published_it_and_leaves_flagged_ones_to_a_person()
    {
        var tenant = await host.ProvisionAsync();
        (await host.SendAsync(Publish(tenant, new Terms { AutoApprove = true }))).Dispose();

        var clean = await host.SubmitAsync(tenant, Entry());
        var flagged = await host.SubmitAsync(tenant, Entry("OVERLAP"));

        var items = await ItemsAsync(tenant);
        Status(items, clean).Should().Be("approved");
        Status(items, flagged).Should().Be("pending");
        (await host.RowsAsync($"SELECT kind || '|' || actor FROM verification.review_actions WHERE tenant_id = '{tenant}'")).Should().Equal("auto_approve|policy:1");
        (await host.RowsAsync($"SELECT (payload::jsonb->>'policyVersion') || '|' || (payload::jsonb->>'policyPublishedBy') FROM audit.ledger_entries WHERE tenant_id = '{tenant}' "
            + "AND event_type = 'verification.review_item_auto_approved.v1'")).Should().Equal("1|admin-1");
    }

    [Fact]
    [Trait("TestCase", "TC-P2-VER-007")]
    public async Task An_item_keeps_the_policy_version_it_started_under_when_a_new_one_is_published()
    {
        var tenant = await host.ProvisionAsync();
        (await host.SendAsync(Publish(tenant, new Terms { SlaHours = 24 }))).Dispose();
        var before = await host.SubmitAsync(tenant, Entry());
        (await host.SendAsync(Publish(tenant, new Terms { SlaHours = 4 }))).Dispose();
        var after = await host.SubmitAsync(tenant, Entry());

        var items = await ItemsAsync(tenant);
        var first = items.Single(i => RecordOf(i) == before);
        var second = items.Single(i => RecordOf(i) == after);
        first.GetProperty("policyVersion").GetInt32().Should().Be(1);
        second.GetProperty("policyVersion").GetInt32().Should().Be(2);
        (first.GetProperty("dueAt").GetDateTimeOffset() - first.GetProperty("createdAt").GetDateTimeOffset()).Should().Be(TimeSpan.FromHours(24));
        (second.GetProperty("dueAt").GetDateTimeOffset() - second.GetProperty("createdAt").GetDateTimeOffset()).Should().Be(TimeSpan.FromHours(4));
    }

    [Fact]
    [Trait("Story", "US-P2-VER-06")]
    [Trait("TestCase", "TC-P2-VER-005")]
    public async Task An_entry_waiting_past_its_due_time_escalates_once_to_the_policys_role_and_a_decided_one_does_not()
    {
        var tenant = await host.ProvisionAsync();
        (await host.SendAsync(Publish(tenant, new Terms { SlaHours = 2, EscalateTo = "executive" }))).Dispose();
        var waiting = await host.SubmitAsync(tenant, Entry());
        var decided = await host.SubmitAsync(tenant, Entry());
        var decidedItem = (await ItemsAsync(tenant)).Single(i => RecordOf(i) == decided);
        using (var approve = await host.SendAsync(ApiCall.Post($"{Items}/{decidedItem.GetProperty("id").GetGuid()}/approve") with { Token = Admin(tenant) }))
        {
            approve.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var escalate = host.Services.GetRequiredService<Application.EscalateOverdueReviews>();
        var early = await escalate.RunAtAsync(DateTimeOffset.UtcNow.AddHours(1), Ct);
        var due = await escalate.RunAtAsync(DateTimeOffset.UtcNow.AddHours(3), Ct);
        var again = await escalate.RunAtAsync(DateTimeOffset.UtcNow.AddHours(4), Ct);

        early.Escalated.Should().Be(0, "not due yet");
        due.Escalated.Should().BeGreaterThanOrEqualTo(1);
        again.FailedTenants.Should().Be(0);
        var items = await ItemsAsync(tenant);
        items.Single(i => RecordOf(i) == waiting).GetProperty("escalatedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        items.Single(i => RecordOf(i) == decided).GetProperty("escalatedAt").ValueKind.Should().Be(JsonValueKind.Null);
        (await host.ListAsync(Queue(tenant, "?overdue=true"))).Select(RecordOf).Should().Equal(waiting);
        (await host.RowsAsync($"SELECT (payload::jsonb->>'escalateTo') || '|' || (payload::jsonb->>'policyVersion') FROM audit.ledger_entries WHERE tenant_id = '{tenant}' "
            + "AND event_type = 'verification.review_item_escalated.v1'")).Should().Equal(["executive|1"], "escalated once, to the role of the policy it started under");
    }

    private static string Status(List<JsonElement> items, Guid record) =>
        items.Single(i => RecordOf(i) == record).GetProperty("status").GetString()!;

    /// <summary>A new version for shift entries, published by the company's administrator who just signed in.</summary>
    private static ApiCall Publish(Guid tenant, Terms terms) =>
        ApiCall.Put($"{Policies}/{ReviewRecordTypes.ShiftEntry}", terms) with { Token = Recent(tenant, "admin-1") };

    private Task<List<JsonElement>> PoliciesAsync(Guid tenant) => host.ListAsync(ApiCall.Get(Policies) with { Token = Admin(tenant) });

    private Task<List<JsonElement>> ItemsAsync(Guid tenant) => host.ListAsync(Queue(tenant, "?status=all"));
}
