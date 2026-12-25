using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Karry.Modules.Verification.Contracts;
using Karry.Modules.Verification.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using static Karry.Modules.Verification.Tests.VerificationCalls;
using static Karry.Modules.Verification.Tests.VerificationRecords;

namespace Karry.Modules.Verification.Tests;

/// <summary>
/// The controller's queue (US-P2-VER-01, ADR-0038 §1, §3): risk order on the server (overdue, flagged, the rest, each
/// oldest first) with a cursor that pages without gaps; filters by asset, producer, flag and covered time; an unchanged
/// page answers 304 to a poll.
/// </summary>
[Trait("Story", "US-P2-VER-01")]
public sealed class ReviewQueueTests(VerificationHost host) : IClassFixture<VerificationHost>
{
    /// <summary>A shift entry's version 2 of an 8-hour morning shift, with these flags.</summary>
    private static SubmittedRecord ShiftEntry(IReadOnlyList<string> flags) => new()
    {
        RecordType = ReviewRecordTypes.ShiftEntry,
        RecordId = Guid.CreateVersion7(),
        RecordVersion = 2,
        RecordHash = "sha256:" + new string('a', 64),
        SiteId = Guid.CreateVersion7(),
        ProducedBy = Guid.CreateVersion7(),
        AssetId = null,
        CoveredFrom = Morning,
        CoveredTo = Morning.AddHours(8),
        Flags = flags,
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void An_item_ranks_flagged_when_submitted_with_flags_and_overdue_once_escalated()
    {
        var clock = TimeProvider.System;
        var plain = ReviewItem.Submit(clock, new TenantId(Guid.CreateVersion7()), ShiftEntry([]));
        var flagged = ReviewItem.Submit(clock, new TenantId(Guid.CreateVersion7()), ShiftEntry(["RULE-FO-01"]));
        plain.Pin(clock, EffectivePolicy.Defaults);

        (plain.Risk, flagged.Risk).Should().Be((ReviewRisk.None, ReviewRisk.Flagged));
        plain.Escalate(clock, plain.DueAt.AddMinutes(1), "site-manager").Should().NotBeNull();
        plain.Risk.Should().Be(ReviewRisk.Overdue);
    }

    [Fact]
    public async Task By_risk_overdue_come_first_then_flagged_then_the_rest_each_oldest_first_and_pages_have_no_gaps()
    {
        var tenant = await host.ProvisionAsync();
        var site = Guid.CreateVersion7();
        var plainOld = await host.SubmitAsync(tenant, Entry() with { SiteId = site });
        var flaggedOld = await host.SubmitAsync(tenant, Entry("RULE-FO-01") with { SiteId = site });
        var overdue = await host.SubmitAsync(tenant, Entry() with { SiteId = site });
        var plainNew = await host.SubmitAsync(tenant, Entry() with { SiteId = site });
        var flaggedNew = await host.SubmitAsync(tenant, Entry("RULE-FO-03") with { SiteId = site });
        await host.ExecuteAsync($"UPDATE verification.review_items SET escalated_at = now(), risk = {ReviewRisk.Overdue} WHERE record_id = '{overdue}'");

        var all = (await host.ListAsync(Queue(tenant, "?sort=risk"))).Select(RecordOf).ToList();
        var paged = new List<Guid>();
        Guid? cursor = null;
        do
        {
            var page = await host.PageAsync(Queue(tenant, "?sort=risk&limit=2" + (cursor is { } c ? $"&cursor={c}" : "")));
            paged.AddRange(page.GetProperty("items").EnumerateArray().Select(RecordOf));
            cursor = page.GetProperty("nextCursor").ValueKind == JsonValueKind.Null ? null : page.GetProperty("nextCursor").GetGuid();
        }
        while (cursor is not null);

        all.Should().Equal(overdue, flaggedOld, flaggedNew, plainOld, plainNew);
        paged.Should().Equal(all, "the cursor carries the risk of the last item of the page");
        (await host.ListAsync(Queue(tenant))).Select(RecordOf).Should().Equal([plainOld, flaggedOld, overdue, plainNew, flaggedNew], "by default the oldest come first");
    }

    [Fact]
    public async Task The_queue_filters_by_asset_producer_flag_and_covered_time_and_refuses_what_it_does_not_know()
    {
        var tenant = await host.ProvisionAsync();
        var (site, asset, driver) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var onAsset = await host.SubmitAsync(tenant, Entry() with { SiteId = site, AssetId = asset });
        var byDriver = await host.SubmitAsync(tenant, Entry() with { SiteId = site, ProducedBy = driver });
        var skewed = await host.SubmitAsync(tenant, Entry("RULE-FO-03", "RULE-FO-04") with { SiteId = site });
        var nextDay = await host.SubmitAsync(tenant, Entry() with { SiteId = site, CoveredFrom = Morning.AddDays(1), CoveredTo = Morning.AddDays(1).AddHours(8) });

        (await host.ListAsync(Queue(tenant, $"?assetId={asset}"))).Select(RecordOf).Should().Equal(onAsset);
        (await host.ListAsync(Queue(tenant, $"?producedBy={driver}"))).Select(RecordOf).Should().Equal(byDriver);
        (await host.ListAsync(Queue(tenant, "?flag=RULE-FO-04"))).Select(RecordOf).Should().Equal(skewed);
        (await host.ListAsync(Queue(tenant, "?flag=RULE-FO-01"))).Should().BeEmpty();
        (await host.ListAsync(Queue(tenant, $"?coveredFrom={Uri.EscapeDataString(Morning.AddHours(12).ToString("O"))}"))).Select(RecordOf).Should().Equal(nextDay);
        (await host.ListAsync(Queue(tenant, $"?coveredBefore={Uri.EscapeDataString(Morning.AddHours(12).ToString("O"))}"))).Should().HaveCount(3);
        var refusals = new List<string?>();
        foreach (var query in new[] { "?sort=newest", "?flag=a%27%20OR%201%3D1", $"?flag={new string('F', 61)}",
            $"?coveredFrom={Uri.EscapeDataString(Morning.ToString("O"))}&coveredBefore={Uri.EscapeDataString(Morning.ToString("O"))}" })
        {
            using var response = await host.SendAsync(Queue(tenant, query));
            refusals.Add(response.StatusCode == HttpStatusCode.BadRequest ? (await Json(response)).GetProperty("code").GetString() : null);
        }

        refusals.Should().Equal("verification.sort_invalid", "verification.flag_invalid", "verification.flag_invalid", "verification.range_invalid");
    }

    [Fact]
    [Trait("TestCase", "TC-P2-VER-010")]
    public async Task A_poll_of_an_unchanged_page_is_a_304_without_a_body_and_a_new_entry_changes_the_tag()
    {
        var tenant = await host.ProvisionAsync();
        var site = Guid.CreateVersion7();
        await host.SubmitAsync(tenant, Entry() with { SiteId = site });

        using var first = await host.SendAsync(Queue(tenant, "?sort=risk"));
        var tag = first.Headers.ETag?.ToString();
        using var unchanged = await PollAsync(tenant, tag);
        var flagged = await host.SubmitAsync(tenant, Entry("RULE-FO-01") with { SiteId = site });
        using var changed = await PollAsync(tenant, tag);

        tag.Should().NotBeNullOrEmpty();
        unchanged.StatusCode.Should().Be(HttpStatusCode.NotModified);
        (await unchanged.Content.ReadAsByteArrayAsync(Ct)).Should().BeEmpty();
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        changed.Headers.ETag?.ToString().Should().NotBe(tag);
        RecordOf((await Json(changed)).GetProperty("items")[0]).Should().Be(flagged, "a new flagged entry comes first");
    }

    [Fact]
    [Trait("Story", "US-P2-VER-06")]
    public async Task A_sites_counts_for_the_daily_digest_are_its_waiting_items_those_overdue_and_the_days_corrections()
    {
        var tenant = await host.ProvisionAsync();
        var (site, elsewhere) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var overdue = await host.SubmitAsync(tenant, Entry() with { SiteId = site });
        await host.SubmitAsync(tenant, Entry() with { SiteId = site });
        var correctedToday = await host.SubmitAsync(tenant, Entry() with { SiteId = site });
        var correctedLastWeek = await host.SubmitAsync(tenant, Entry() with { SiteId = site });
        await host.SubmitAsync(tenant, Entry() with { SiteId = elsewhere });
        await host.ExecuteAsync($"UPDATE verification.review_items SET due_at = now() - interval '1 hour' WHERE record_id = '{overdue}'");
        await host.ExecuteAsync($"UPDATE verification.review_items SET status = 'approved', corrected_by = 'ctl-1', created_at = now() - interval '2 hours' WHERE record_id = '{correctedToday}'");
        await host.ExecuteAsync($"UPDATE verification.review_items SET status = 'approved', corrected_by = 'ctl-1', created_at = now() - interval '7 days' WHERE record_id = '{correctedLastWeek}'");

        await using var scope = host.ScopeOf(tenant);
        var now = DateTimeOffset.UtcNow;
        var counts = await scope.ServiceProvider.GetRequiredService<IReviewCounts>().OfSiteAsync(site, now.AddDays(-1), now, Ct);

        counts.Should().Be(new ReviewCounts(Pending: 2, Overdue: 1, Corrected: 1));
    }

    /// <summary>A poll of the queue by risk, with the tag of the page the console has.</summary>
    private async Task<HttpResponseMessage> PollAsync(Guid tenant, string? tag)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Items + "?sort=risk");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Admin(tenant));
        request.Headers.TryAddWithoutValidation("If-None-Match", tag);
        return await host.Client.SendAsync(request, Ct);
    }
}
