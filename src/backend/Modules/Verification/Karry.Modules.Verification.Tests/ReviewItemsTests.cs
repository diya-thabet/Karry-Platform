using System.Net;
using System.Text.Json;
using Karry.Modules.Verification.Contracts;
using Karry.Testing;
using Npgsql;
using static Karry.Modules.Verification.Tests.VerificationCalls;
using static Karry.Modules.Verification.Tests.VerificationRecords;

namespace Karry.Modules.Verification.Tests;

/// <summary>
/// Review items (ADR-0037 §1, §2): another module submits a record version in its own transaction; one item per
/// version, ledgered, never deleted; the queue lists the items of the caller's sites, oldest first, never another
/// company's.
/// </summary>
[Trait("Story", "US-P2-VER-02")]
public sealed class ReviewItemsTests(VerificationHost host) : IClassFixture<VerificationHost>
{
    [Fact]
    public async Task A_submitted_version_becomes_one_pending_item_ledgered_and_submitting_it_again_changes_nothing()
    {
        var tenant = await host.ProvisionAsync();
        var entry = Entry("OVERLAP");

        await host.SubmitAsync(tenant, entry);
        await host.SubmitAsync(tenant, entry);
        await host.SubmitAsync(tenant, entry with { RecordVersion = 3 });

        var items = await host.ListAsync(Queue(tenant));
        items.Select(i => i.GetProperty("recordVersion").GetInt32()).Should().BeEquivalentTo([2, 3]);
        var item = items.Single(i => i.GetProperty("recordVersion").GetInt32() == 2);
        (item.GetProperty("recordType").GetString(), item.GetProperty("recordId").GetGuid(), item.GetProperty("status").GetString())
            .Should().Be((ReviewRecordTypes.ShiftEntry, entry.RecordId, "pending"));
        item.GetProperty("recordHash").GetString().Should().Be(entry.RecordHash);
        item.GetProperty("producedBy").GetGuid().Should().Be(entry.ProducedBy);
        item.GetProperty("flags").EnumerateArray().Select(f => f.GetString()).Should().Equal("OVERLAP");
        (await host.RowsAsync($"SELECT count(*)::text FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type = 'verification.review_item_created.v1'"))
            .Should().Equal(["2"], "one per version, the repeated submission adds nothing");
    }

    [Fact]
    public async Task An_item_is_never_deleted()
    {
        var tenant = await host.ProvisionAsync();
        await host.SubmitAsync(tenant, Entry());

        await FluentActions.Awaiting(() => host.ExecuteAsAppAsync(tenant, "DELETE FROM verification.review_items")).Should().ThrowAsync<PostgresException>();
        await FluentActions.Awaiting(() => host.ExecuteAsAppAsync(tenant, "TRUNCATE verification.review_items")).Should().ThrowAsync<PostgresException>();
    }

    [Fact]
    public async Task The_queue_pages_oldest_first_filters_by_status_and_rejects_what_it_does_not_know()
    {
        var tenant = await host.ProvisionAsync();
        var site = Guid.CreateVersion7();
        var roots = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var entry = Entry() with { SiteId = site };
            roots.Add(entry.RecordId);
            await host.SubmitAsync(tenant, entry);
        }

        var first = await host.PageAsync(Queue(tenant, "?limit=2"));
        var second = await host.PageAsync(Queue(tenant, $"?limit=2&cursor={first.GetProperty("nextCursor").GetGuid()}"));

        var pages = first.GetProperty("items").EnumerateArray().Concat(second.GetProperty("items").EnumerateArray()).Select(RecordOf).ToList();
        first.GetProperty("items").GetArrayLength().Should().Be(2);
        pages.Should().BeEquivalentTo(roots);
        second.GetProperty("nextCursor").ValueKind.Should().Be(JsonValueKind.Null);
        (await host.ListAsync(Queue(tenant, "?status=reviewed"))).Should().BeEmpty();
        (await host.ListAsync(Queue(tenant, "?status=all"))).Should().HaveCount(3);
        (await host.ListAsync(Queue(tenant, "?recordType=weighbridge.ticket"))).Should().BeEmpty();
        (await host.SendAsync(Queue(tenant, "?status=done"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await host.SendAsync(Queue(tenant, "?limit=0"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await host.SendAsync(Queue(tenant, "?limit=201"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_controller_reads_the_items_of_their_sites_an_operator_none_and_another_company_never()
    {
        var (tenant, other) = (await host.ProvisionAsync(), await host.ProvisionAsync());
        var (north, south) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var mine = Entry() with { SiteId = north };
        await host.SubmitAsync(tenant, mine);
        await host.SubmitAsync(tenant, Entry() with { SiteId = south });
        host.SiteOf[VerificationHost.Controller] = north;

        var controller = await host.ListAsync(Queue(tenant) with { Token = TestTokens.ForTenant(tenant, VerificationHost.Controller) });
        var field = await host.SendAsync(Queue(tenant) with { Token = TestTokens.ForTenant(tenant, VerificationHost.Operator) });
        var elsewhere = await host.ListAsync(Queue(other));

        controller.Select(RecordOf).Should().Equal(mine.RecordId);
        field.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        elsewhere.Should().BeEmpty();
    }
}
