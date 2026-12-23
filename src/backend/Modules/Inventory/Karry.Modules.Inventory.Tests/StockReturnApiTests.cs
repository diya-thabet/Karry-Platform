using System.Net;
using Karry.BuildingBlocks.Outbox;
using Karry.Modules.Inventory.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Inventory.Tests;

/// <summary>Unused parts coming back to the store they left (US-P5-INV-06 AC1, ADR-0058 §7).</summary>
[Trait("Story", "US-P5-INV-06")]
public sealed class StockReturnApiTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private static string[] These(params string[] serials) => serials;

    [Fact]
    public async Task What_comes_back_is_worth_what_it_cost_when_it_left_not_todays_average()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 2, unitPrice = 5 });
        var issue = (await store.IssueAsync(new { itemId = item, quantity = 1 })).Id;
        await store.ReceiveAsync(new { itemId = item, quantity = 10, unitPrice = 50 });

        var back = await store.ReturnAsync(issue, new { line = 0, quantity = 1 });

        back.Status.Should().Be(HttpStatusCode.Created);
        back.Body.GetProperty("total").GetDecimal().Should().Be(5m);
        var held = await store.HeldAsync(item);
        (held.GetProperty("quantity").GetDecimal(), held.GetProperty("value").GetDecimal()).Should().Be((12m, 510m));
        var listed = (await store.GetAsync(new($"warehouses/{store.Store}/returns"))).Body.GetProperty("items").EnumerateArray().Should().ContainSingle().Which;
        listed.GetProperty("issueId").GetGuid().Should().Be(issue);
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Parts_returned_one_by_one_add_up_to_what_was_issued_and_no_more_comes_back()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 1, unitPrice = 10.0001m }, new { itemId = item, quantity = 2, unitPrice = 0 });
        var issue = (await store.IssueAsync(new { itemId = item, quantity = 3 })).Id;

        // Two of them in one return, on two lines: the second line counts what the first brings back.
        var first = await store.ReturnAsync(issue, new { line = 0, quantity = 1 }, new { line = 0, quantity = 1 });
        var last = await store.ReturnAsync(issue, new { line = 0, quantity = 1 });
        var more = await store.ReturnAsync(issue, new { line = 0, quantity = 1 });

        (first.Body.GetProperty("total").GetDecimal() + last.Body.GetProperty("total").GetDecimal()).Should().Be(10.0001m);
        more.Code.Should().Be("inventory.return_too_much");
        (await store.HeldAsync(item)).GetProperty("value").GetDecimal().Should().Be(10.0001m);
    }

    [Fact]
    public async Task Two_returns_of_the_same_part_at_once_let_one_through()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 1, unitPrice = 5 });
        var issue = (await store.IssueAsync(new { itemId = item, quantity = 1 })).Id;

        var answers = await Task.WhenAll(store.ReturnAsync(issue, new { line = 0, quantity = 1 }), store.ReturnAsync(issue, new { line = 0, quantity = 1 }));

        answers.Select(answer => answer.Status).Order().Should().Equal(HttpStatusCode.Created, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_piece_comes_back_once_and_can_be_issued_again()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("INJ", Followed.BySerial);
        await store.ReceiveAsync(new { itemId = item, quantity = 3, unitPrice = 450, serials = These("S-1", "S-2", "S-3") });
        var issue = (await store.IssueAsync(new { itemId = item, quantity = 2, serials = These("S-1", "S-2") })).Id;

        (await store.ReturnAsync(issue, new { line = 0, quantity = 1 })).Code.Should().Be("inventory.return_line_invalid", "the piece is not named");
        (await store.ReturnAsync(issue, new { line = 0, quantity = 1, serials = These("S-3") })).Code.Should().Be("inventory.return_line_invalid", "that piece never left");
        (await store.ReturnAsync(issue, new { line = 0, quantity = 1, serials = These("s-1 ") })).Status.Should().Be(HttpStatusCode.Created);
        (await store.ReturnAsync(issue, new { line = 0, quantity = 1, serials = These("S-1") })).Code.Should().Be("inventory.return_too_much");
        (await store.IssueAsync(new { itemId = item, quantity = 1, serials = These("S-1") })).Status.Should().Be(HttpStatusCode.Created);
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_lot_comes_back_to_its_lot_and_to_the_bin_named()
    {
        var store = await StoreDriver.StartAsync(host);
        var bin = (await store.PostAsync(new($"warehouses/{store.Store}/bins"), new { code = "A-01" })).Id;
        var item = await store.ItemAsync("GRAISSE", Followed.ByLot);
        await store.ReceiveAsync(new { itemId = item, quantity = 5, unitPrice = 2, lot = "L-1", binId = bin });
        var issue = (await store.IssueAsync(new { itemId = item, quantity = 3, lot = "L-1", binId = bin })).Id;

        (await store.ReturnAsync(issue, new { line = 0, quantity = 1 })).Code.Should().Be("inventory.bin_required");
        (await store.ReturnAsync(issue, new { line = 0, quantity = 1, binId = bin })).Status.Should().Be(HttpStatusCode.Created);

        var held = await store.HeldAsync(item);
        held.GetProperty("lots")[0].GetProperty("quantity").GetDecimal().Should().Be(3m);
        held.GetProperty("placed")[0].GetProperty("quantity").GetDecimal().Should().Be(3m);
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_return_names_an_issue_of_the_store_a_line_of_it_and_a_quantity()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 2, unitPrice = 5 });
        var issue = (await store.IssueAsync(new { itemId = item, quantity = 1 })).Id;

        (await store.ReturnAsync(Guid.NewGuid(), new { line = 0, quantity = 1 })).Code.Should().Be("inventory.issue_not_found");
        (await store.ReturnAsync(issue)).Code.Should().Be("inventory.return_lines_invalid");
        (await store.ReturnAsync(issue, new { line = 1, quantity = 1 })).Code.Should().Be("inventory.return_line_invalid");
        (await store.ReturnAsync(issue, new { line = 0, quantity = 0 })).Code.Should().Be("inventory.return_line_invalid");
        store.Subject = InventoryHost.Finance;
        (await store.ReturnAsync(issue, new { line = 0, quantity = 1 })).Status.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task What_came_back_is_taken_off_the_cost_of_the_work_order_through_the_outbox()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 3, unitPrice = 4 });
        var issue = (await store.IssueAsync(new { itemId = item, quantity = 3 })).Id;
        var back = (await store.ReturnAsync(issue, new { line = 0, quantity = 2 })).Id;

        await host.Services.GetRequiredService<OutboxDispatcher<InventoryDbContext>>().DispatchPendingAsync(1000, TestContext.Current.CancellationToken);

        var told = host.Targets.Told.Single(summary => summary.IssueId == back);
        (told.WorkOrderId, told.Total, told.Lines[0].Quantity).Should().Be((store.Order, -8m, -2m));
    }

    [Fact]
    public async Task One_piece_named_on_two_lines_of_an_issue_does_not_leave_twice()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("INJ", Followed.BySerial);
        await store.ReceiveAsync(new { itemId = item, quantity = 2, unitPrice = 450, serials = These("S-1", "S-2") });

        var twice = await store.IssueAsync(new { itemId = item, quantity = 1, serials = These("S-1") }, new { itemId = item, quantity = 1, serials = These("s-1") });

        twice.Code.Should().Be("inventory.issue_batch_invalid");
        (await store.HeldAsync(item)).GetProperty("quantity").GetDecimal().Should().Be(2m);
    }

    [Fact]
    public async Task A_piece_leaves_the_bin_it_is_in_and_no_other()
    {
        var store = await StoreDriver.StartAsync(host);
        var (here, there) = ((await store.PostAsync(new($"warehouses/{store.Store}/bins"), new { code = "A-01" })).Id, (await store.PostAsync(new($"warehouses/{store.Store}/bins"), new { code = "A-02" })).Id);
        var item = await store.ItemAsync("INJ", Followed.BySerial);
        await store.ReceiveAsync(new { itemId = item, quantity = 1, unitPrice = 450, serials = These("S-1"), binId = here }, new { itemId = item, quantity = 1, unitPrice = 450, serials = These("S-2"), binId = there });

        (await store.IssueAsync(new { itemId = item, quantity = 1, serials = These("S-1"), binId = there })).Code.Should().Be("inventory.issue_serial_missing");
        (await store.IssueAsync(new { itemId = item, quantity = 1, serials = These("S-1"), binId = here })).Status.Should().Be(HttpStatusCode.Created);
    }
}
