using System.Net;
using System.Text.Json;
using Karry.BuildingBlocks.Outbox;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Verification.Contracts;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Karry.Modules.Verification.Tests.PendingItems;
using static Karry.Modules.Verification.Tests.VerificationCalls;
using static Karry.Modules.Verification.Tests.VerificationRecords;

namespace Karry.Modules.Verification.Tests;

/// <summary>
/// Approve and reject (ADR-0037 §2–§4): only the version the reviewer saw, one decision per item, never on one's own
/// entry or a machine one drove then, with the permissions of the moment; every decision ledgered with the record's hash.
/// </summary>
[Trait("Story", "US-P2-VER-02")]
public sealed class ReviewDecisionsTests(VerificationHost host) : IClassFixture<VerificationHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_approval_decides_the_item_once_with_the_records_hash_in_the_ledger()
    {
        var tenant = await host.ProvisionAsync();
        var item = await host.PendingAsync(tenant, Entry());

        using var approved = await host.SendAsync(item.Approve() with { IfMatch = item.Tag() });
        using var again = await host.SendAsync(item.Approve() with { IfMatch = approved.Headers.ETag!.Tag });

        approved.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(approved)).GetProperty("status").GetString().Should().Be("approved");
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeOf(again)).Should().Be("verification.item_decided");
        (await host.RowsAsync($"SELECT payload::jsonb->>'recordHash' || '|' || coalesce(payload::jsonb->>'actor', '-') FROM audit.ledger_entries WHERE tenant_id = '{tenant}' "
            + "AND event_type = 'verification.review_item_approved.v1'")).Should().Equal($"{Hash}|admin-1");
        (await host.RowsAsync($"SELECT kind || '|' || record_hash FROM verification.review_actions WHERE tenant_id = '{tenant}'")).Should().Equal($"approve|{Hash}");
    }

    [Fact]
    [Trait("Story", "US-P2-SIG-05")]
    public async Task A_records_outcome_for_documents_is_its_status_and_who_decided_when_and_why()
    {
        var tenant = await host.ProvisionAsync();
        var (approved, rejected, waiting) = (await host.PendingAsync(tenant, Entry()), await host.PendingAsync(tenant, Entry()), await host.PendingAsync(tenant, Entry()));
        (await host.SendAsync(approved.Approve() with { IfMatch = approved.Tag() })).Dispose();
        (await host.SendAsync(rejected.Reject("photo_unreadable", "The end photo is blurred, retake it.") with { IfMatch = rejected.Tag() })).Dispose();

        await using var scope = host.ScopeOf(tenant);
        var outcomes = await scope.ServiceProvider.GetRequiredService<IReviewOutcomes>()
            .OfRecordsAsync([approved.RecordId, rejected.RecordId, waiting.RecordId, Guid.CreateVersion7()], Ct);

        outcomes.Select(o => (o.RecordId, o.Status, o.DecidedBy, o.ReasonCode)).Should().BeEquivalentTo([
            (approved.RecordId, "approved", (string?)"admin-1", (string?)null),
            (rejected.RecordId, "rejected", (string?)"admin-1", (string?)"photo_unreadable"),
            (waiting.RecordId, "pending", (string?)null, (string?)null),
        ], "a record never submitted is left out");
        outcomes.Where(o => o.DecidedBy is not null).Should().OnlyContain(o => o.DecidedAt != null);
    }

    [Fact]
    [Trait("TestCase", "TC-P2-VER-008")]
    public async Task Two_controllers_acting_on_one_item_at_once_one_wins_the_other_gets_a_conflict_and_a_stale_version_is_refused()
    {
        var tenant = await host.ProvisionAsync();
        var item = await host.PendingAsync(tenant, Entry());
        var version = item.Tag();

        using var stale = await host.SendAsync(item.Approve() with { IfMatch = "\"999\"" });
        var both = await Task.WhenAll(
            host.SendAsync(item.Approve() with { IfMatch = version }),
            host.SendAsync(item.Reject("wrong_reading", "The end reading does not match the photo.") with { IfMatch = version }));

        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeOf(stale)).Should().Be("request.version_conflict");
        both.Select(r => r.StatusCode).Should().BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Conflict]);
        (await host.RowsAsync($"SELECT kind FROM verification.review_actions WHERE tenant_id = '{tenant}'")).Should().ContainSingle("only the winner's decision is kept");
        foreach (var response in both)
        {
            response.Dispose();
        }
    }

    [Fact]
    [Trait("Story", "US-P2-VER-03")]
    public async Task A_rejection_needs_a_known_reason_and_a_comment_and_is_ledgered_with_both()
    {
        var tenant = await host.ProvisionAsync();
        var item = await host.PendingAsync(tenant, Entry());

        using var noReason = await host.SendAsync(item.Reject("bad", "The end reading does not match the photo."));
        using var shortComment = await host.SendAsync(item.Reject("wrong_reading", "no"));
        using var rejected = await host.SendAsync(item.Reject("wrong_reading", "  The end reading does not match the photo.  "));

        (await CodeOf(noReason)).Should().Be("verification.reason_invalid");
        (await CodeOf(shortComment)).Should().Be("verification.comment_invalid");
        (await Json(rejected)).GetProperty("status").GetString().Should().Be("rejected");
        (await host.RowsAsync($"SELECT payload::jsonb->>'reasonCode' || '|' || (payload::jsonb->>'comment') FROM audit.ledger_entries WHERE tenant_id = '{tenant}' "
            + "AND event_type = 'verification.review_item_rejected.v1'")).Should().Equal("wrong_reading|The end reading does not match the photo.");
    }

    [Fact]
    [Trait("TestCase", "TC-P2-VER-001")]
    public async Task Nobody_decides_on_their_own_entry_nor_on_a_machine_they_drove_then_and_an_unlinked_or_other_person_may()
    {
        var tenant = await host.ProvisionAsync();
        var (producer, driver, asset) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var own = await host.PendingAsync(tenant, Entry() with { ProducedBy = producer, AssetId = asset });
        var drove = await host.PendingAsync(tenant, Entry() with { AssetId = asset });
        var other = await host.PendingAsync(tenant, Entry() with { AssetId = asset });
        host.People.FieldAccountOf["self-1"] = producer;
        host.People.FieldAccountOf["driver-1"] = driver;
        host.Operated.Drove[(driver, asset)] = true;

        using var ownEntry = await host.SendAsync(own.Approve() with { Token = TestTokens.ForTenant(tenant, "self-1") });
        using var droveIt = await host.SendAsync(drove.Reject("other", "Looks wrong to me, please check it.") with { Token = TestTokens.ForTenant(tenant, "driver-1") });
        using var someoneElse = await host.SendAsync(other.Approve() with { Token = TestTokens.ForTenant(tenant, "self-1") });

        ownEntry.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeOf(ownEntry)).Should().Be("verification.sod_own_record");
        droveIt.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeOf(droveIt)).Should().Be("verification.sod_operated_asset");
        someoneElse.StatusCode.Should().Be(HttpStatusCode.OK, "self-1 neither made this entry nor drove the machine then");
        (await host.RowsAsync($"SELECT count(*)::text FROM verification.review_actions WHERE tenant_id = '{tenant}'")).Should().Equal("1");
    }

    [Fact]
    [Trait("TestCase", "TC-P2-VER-009")]
    public async Task The_permission_is_read_when_the_decision_is_made_and_another_site_or_company_is_not_found()
    {
        var (tenant, other) = (await host.ProvisionAsync(), await host.ProvisionAsync());
        var (north, south) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var item = await host.PendingAsync(tenant, Entry() with { SiteId = north });
        host.SiteOf[VerificationHost.Controller] = north;
        var controller = TestTokens.ForTenant(tenant, VerificationHost.Controller);

        // The controller loaded the queue for north; their role then moves to south before they act.
        (await host.ListAsync(Queue(tenant, "?status=all") with { Token = controller })).Should().ContainSingle();
        host.SiteOf[VerificationHost.Controller] = south;
        using var moved = await host.SendAsync(item.Approve() with { Token = controller });
        using var field = await host.SendAsync(item.Approve() with { Token = TestTokens.ForTenant(tenant, VerificationHost.Operator) });
        using var elsewhere = await host.SendAsync(item.Approve() with { Token = Admin(other) });

        moved.StatusCode.Should().Be(HttpStatusCode.NotFound);
        field.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        elsewhere.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await host.RowsAsync($"SELECT status FROM verification.review_items WHERE tenant_id = '{tenant}'")).Should().Equal("pending");
    }

    [Fact]
    public async Task A_decision_is_never_changed_or_removed()
    {
        var tenant = await host.ProvisionAsync();
        var item = await host.PendingAsync(tenant, Entry());
        (await host.SendAsync(item.Approve())).Dispose();

        await FluentActions.Awaiting(() => host.ExecuteAsAppAsync(tenant, "UPDATE verification.review_actions SET kind = 'reject'")).Should().ThrowAsync<PostgresException>();
        await FluentActions.Awaiting(() => host.ExecuteAsAppAsync(tenant, "DELETE FROM verification.review_actions")).Should().ThrowAsync<PostgresException>();
    }

    [Fact]
    [Trait("Story", "US-P2-VER-03")]
    public async Task The_tablet_pulls_the_decisions_of_its_site_over_the_last_14_days_with_the_reason_of_a_rejection()
    {
        var tenant = await host.ProvisionAsync();
        var (site, elsewhere) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var today = DateTimeOffset.UtcNow.AddHours(-10);
        var approved = await host.PendingAsync(tenant, (Entry() with { SiteId = site }).From(today));
        var rejected = await host.PendingAsync(tenant, (Entry() with { SiteId = site }).From(today));
        await host.PendingAsync(tenant, (Entry() with { SiteId = site }).From(today));
        var other = await host.PendingAsync(tenant, (Entry() with { SiteId = elsewhere }).From(today));
        var old = await host.PendingAsync(tenant, (Entry() with { SiteId = site }).From(today.AddDays(-15)));
        foreach (var item in new[] { approved, other, old })
        {
            (await host.SendAsync(item.Approve())).Dispose();
        }

        (await host.SendAsync(rejected.Reject("photo_unreadable", "The end photo is blurred, retake it."))).Dispose();

        await using var scope = host.ScopeOf(tenant);
        var delta = (await scope.ServiceProvider.GetServices<Karry.BuildingBlocks.Sync.ISyncSource>().Single(source => source.GetType().Name == "ReviewOutcomesSync").ChangesAsync(new(Guid.CreateVersion7(), site), null, Ct)).Single();

        delta.Name.Should().Be("reviewOutcomes");
        delta.Replace.Should().BeTrue();
        JsonSerializer.Serialize(delta.Upserts, JsonSerializerOptions.Web).Should()
            .Contain($"\"id\":\"{approved.Id}\"").And.Contain($"\"id\":\"{rejected.Id}\"")
            .And.Contain("\"status\":\"rejected\",\"reasonCode\":\"photo_unreadable\",\"comment\":\"The end photo is blurred, retake it.\"")
            .And.NotContain(other.Id.ToString()).And.NotContain(old.Id.ToString());
        delta.Upserts.Should().HaveCount(2, "the pending item is not decided, the other site's and the old one are out of scope");
    }

    [Fact]
    [Trait("TestCase", "TC-P2-VER-002")]
    public async Task A_bulk_approval_is_one_decision_with_one_ledger_entry_listing_every_hash()
    {
        var tenant = await host.ProvisionAsync();
        var items = new[] { await host.PendingAsync(tenant, Entry()), await host.PendingAsync(tenant, Entry()), await host.PendingAsync(tenant, Entry()) };

        using var response = await host.SendAsync(ApproveAll(tenant, items));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await Json(response);
        body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("status").GetString()).Should().Equal("approved", "approved", "approved");
        var batch = body.GetProperty("batchId").GetGuid();
        (await host.RowsAsync($"SELECT (payload::jsonb->>'batchId') || '|' || jsonb_array_length(payload::jsonb->'itemIds') || '|' || jsonb_array_length(payload::jsonb->'recordHashes') "
            + $"FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'verification.review_items_bulk_approved.v1'")).Should().Equal($"{batch}|3|3");
        (await host.RowsAsync($"SELECT count(*)::text FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'verification.review_item_approved.v1'"))
            .Should().Equal(["0"], "one ledger entry for the whole decision");
        (await host.RowsAsync($"SELECT batch_id::text FROM verification.review_actions WHERE tenant_id = '{tenant}'")).Should().Equal(batch.ToString(), batch.ToString(), batch.ToString());
    }

    [Fact]
    [Trait("TestCase", "TC-P2-VER-002")]
    public async Task A_bulk_approval_with_a_flagged_decided_or_own_entry_approves_nothing()
    {
        var tenant = await host.ProvisionAsync();
        var producer = Guid.CreateVersion7();
        var clean = await host.PendingAsync(tenant, Entry());
        var flagged = await host.PendingAsync(tenant, Entry("RULE-FO-02"));
        var decided = await host.PendingAsync(tenant, Entry());
        (await host.SendAsync(decided.Approve())).Dispose();
        var own = await host.PendingAsync(tenant, Entry() with { ProducedBy = producer });
        host.People.FieldAccountOf["bulk-self"] = producer;

        using var withFlag = await host.SendAsync(ApproveAll(tenant, clean, flagged));
        using var withDecided = await host.SendAsync(ApproveAll(tenant, clean, decided));
        using var withOwn = await host.SendAsync(ApproveAll(tenant, clean, own) with { Token = TestTokens.ForTenant(tenant, "bulk-self") });
        using var empty = await host.SendAsync(ApproveAll(tenant));
        using var twice = await host.SendAsync(ApproveAll(tenant, clean, clean));

        withFlag.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeOf(withFlag)).Should().Be("verification.bulk_flagged");
        (await CodeOf(withDecided)).Should().Be("request.version_conflict", "deciding it moved its version: the batch was made from an older screen");
        (await CodeOf(withOwn)).Should().Be("verification.sod_own_record");
        (await CodeOf(empty)).Should().Be("verification.bulk_size");
        (await CodeOf(twice)).Should().Be("verification.bulk_size");
        (await host.RowsAsync($"SELECT status FROM verification.review_items WHERE id IN ('{clean.Id}', '{flagged.Id}', '{own.Id}')")).Should().Equal("pending", "pending", "pending");
    }

    [Fact]
    [Trait("Story", "US-P2-VER-04")]
    [Trait("TestCase", "TC-P2-VER-004")]
    public async Task A_correction_within_the_thresholds_keeps_both_versions_ledgers_the_diff_and_approves_the_new_one()
    {
        var tenant = await host.ProvisionAsync();
        var item = await host.PendingAsync(tenant, Entry());
        host.Operated.NextCorrection = OperatedAssets.Within;

        using var stale = await host.SendAsync(item.Correct(new { endValue = "107.5" }, "The photo shows 107.5, not 108.0.") with { Token = TestTokens.ForTenant(tenant, "admin-1") });
        using var shortReason = await host.SendAsync(item.Correct(new { endValue = "107.5" }, "typo"));
        using var corrected = await host.SendAsync(item.Correct(new { endValue = "107.5" }, "The photo shows 107.5, not 108.0."));

        stale.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a correction changes a signed fact: a recent sign-in");
        (await CodeOf(shortReason)).Should().Be("verification.comment_invalid");
        corrected.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await Json(corrected);
        body.GetProperty("corrected").GetProperty("status").GetString().Should().Be("corrected");
        var next = body.GetProperty("next");
        (next.GetProperty("status").GetString(), next.GetProperty("recordVersion").GetInt32(), next.GetProperty("correctedBy").GetString()).Should().Be(("approved", 3, "admin-1"));
        (await host.RowsAsync($"SELECT (payload::jsonb->>'fromHash') || '|' || (payload::jsonb->>'toHash') || '|' || (payload::jsonb->'changes'->0->>'before') || '>' "
            + $"|| (payload::jsonb->'changes'->0->>'after') || '|' || (payload::jsonb->>'material') FROM audit.ledger_entries WHERE tenant_id = '{tenant}' "
            + "AND event_type = 'verification.review_item_corrected.v1'")).Should().Equal($"{Hash}|sha256:{new string('e', 64)}|108.0>107.5|false");
        host.Operated.Corrections.Should().Contain(c => c.Version == 2 && c.Fields.ContainsKey("endValue") && c.Fields["endValue"] == "107.5");
    }

    [Fact]
    [Trait("Story", "US-P2-VER-04")]
    [Trait("TestCase", "TC-P2-VER-003")]
    public async Task A_correction_beyond_the_thresholds_waits_for_a_second_approver_who_is_not_the_corrector()
    {
        var tenant = await host.ProvisionAsync();
        var item = await host.PendingAsync(tenant, Entry());
        host.Operated.NextCorrection = new CorrectionOutcome.Corrected(3, "sha256:" + new string('f', 64), [new FieldChange("endValue", "108.0", "112.0")], Material: true);

        using var corrected = await host.SendAsync(item.Correct(new { endValue = "112.0" }, "The meter was misread: 112.0 on the photo."));
        var next = (await Json(corrected)).GetProperty("next");
        var waiting = new Pending(tenant, next.GetProperty("id").GetGuid(), next.GetProperty("version").GetString()!.Trim('"'), item.RecordId);
        using var byCorrector = await host.SendAsync(waiting.SecondApprove() with { Token = Recent(tenant, "admin-1") });
        using var notRecent = await host.SendAsync(waiting.SecondApprove() with { Token = TestTokens.ForTenant(tenant, "manager-2") });
        using var bySomeoneElse = await host.SendAsync(waiting.SecondApprove() with { Token = Recent(tenant, "manager-2") });
        using var again = await host.SendAsync(waiting.SecondApprove() with { Token = Recent(tenant, "manager-3") });

        next.GetProperty("status").GetString().Should().Be("awaiting_second");
        byCorrector.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeOf(byCorrector)).Should().Be("verification.sod_own_correction");
        notRecent.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Json(bySomeoneElse)).GetProperty("status").GetString().Should().Be("approved");
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ControllersAsync(tenant)).Should().Equal(("admin-1", 1, 0), ("manager-2", 1, 0));
        await host.ExecuteAsync($"UPDATE verification.review_items SET due_at = now() - interval '1 day' WHERE tenant_id = '{tenant}'");
        (await ControllersAsync(tenant)).Should().Equal([("admin-1", 1, 1), ("manager-2", 1, 1)], "a decision after its due time is late");
        (await host.RowsAsync($"SELECT (payload::jsonb->>'correctedBy') || '|' || (payload::jsonb->>'actor') FROM audit.ledger_entries WHERE tenant_id = '{tenant}' "
            + "AND event_type = 'verification.review_item_second_approved.v1'")).Should().Equal("admin-1|manager-2");
        host.Operated.NextCorrection = OperatedAssets.Within;
    }

    [Fact]
    [Trait("Story", "US-P2-VER-04")]
    public async Task A_correction_the_record_refuses_or_one_of_a_version_that_moved_changes_nothing()
    {
        var tenant = await host.ProvisionAsync();
        var item = await host.PendingAsync(tenant, Entry());

        host.Operated.NextCorrection = new CorrectionOutcome.Refused("verification.field_not_correctable", "Only meter values and fuel.");
        using var refused = await host.SendAsync(item.Correct(new { asset = "x" }, "Wrong machine chosen on the tablet."));
        host.Operated.NextCorrection = new CorrectionOutcome.Moved();
        using var moved = await host.SendAsync(item.Correct(new { endValue = "107.5" }, "The photo shows 107.5, not 108.0."));
        host.Operated.NextCorrection = OperatedAssets.Within;

        (await CodeOf(refused)).Should().Be("verification.field_not_correctable");
        moved.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await host.RowsAsync($"SELECT status FROM verification.review_items WHERE tenant_id = '{tenant}'")).Should().Equal("pending");
    }

    /// <summary>The controller ranking: each account, its decisions and how many were late.</summary>
    private async Task<List<(string, int, int)>> ControllersAsync(Guid tenant)
    {
        await using var scope = host.ScopeOf(tenant);
        var board = scope.ServiceProvider.GetServices<ILeaderboards>().Single();
        var ranked = await board.RankAsync(new DashboardScope { Now = DateTimeOffset.UtcNow, Since = DateTimeOffset.UtcNow.AddDays(-1) }, Ct);
        return [.. ranked.Rows.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => (r.Key, r.Total, r.Flagged))];
    }

    [Fact]
    [Trait("Story", "US-P2-NOT-01")]
    [Trait("TestCase", "TC-P2-NOT-001")]
    public async Task A_rejection_notifies_the_entrys_operator_and_an_escalation_the_role_it_names_once_through_the_outbox()
    {
        var tenant = await host.ProvisionAsync();
        var (operatorId, site, manager) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        host.Audiences.Holders[("site-manager", site)] = [manager];
        var rejected = await host.PendingAsync(tenant, Entry() with { SiteId = site, ProducedBy = operatorId });
        await host.PendingAsync(tenant, Entry() with { SiteId = site });
        (await host.SendAsync(rejected.Reject("wrong_reading", "The photo shows 1 248, not 1 250.") with { IfMatch = rejected.Tag() }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        // Overdue now, escalated at the real time: an event dated in the future would wait in the outbox until then.
        await host.ExecuteAsync($"UPDATE verification.review_items SET due_at = now() - interval '1 hour' WHERE tenant_id = '{tenant}' AND status = 'pending'");
        await host.Services.GetRequiredService<Application.EscalateOverdueReviews>().RunAtAsync(DateTimeOffset.UtcNow, Ct);

        var dispatcher = host.Services.GetRequiredService<OutboxDispatcher<Infrastructure.VerificationDbContext>>();
        await dispatcher.DispatchPendingAsync(1000, Ct);
        await dispatcher.DispatchPendingAsync(1000, Ct);

        (await host.RowsAsync($"SELECT type || '|' || recipient_id || '|' || (parameters::jsonb->>'reasonCode') FROM notifications.notifications WHERE tenant_id = '{tenant}' AND type = 'review.rejected'"))
            .Should().Equal([$"review.rejected|{operatorId}|wrong_reading"], "the entry's operator, once");
        (await host.RowsAsync($"SELECT recipient_id::text FROM notifications.notifications WHERE tenant_id = '{tenant}' AND type = 'review.escalated'"))
            .Should().Equal([manager.ToString()], "the policy's escalation role on the site; the rejected one no longer waits");
    }
}
