using System.Net;
using System.Text.Json;

namespace Karry.Modules.Inventory.Tests;

/// <summary>Stock corrected with a reason by one person, once another approves (US-P5-INV-07, ADR-0058 §8).</summary>
[Trait("Story", "US-P5-INV-07")]
public sealed class StockAdjustmentApiTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private static string[] These(params string[] serials) => serials;

    /// <summary>The storekeeper asks for a correction.</summary>
    private static async Task<Answer> SubmitAsync(StoreDriver store, Guid warehouse, params object[] lines)
    {
        store.Subject = InventoryHost.Storekeeper;
        var answer = await store.PostAsync(new($"warehouses/{warehouse}/adjustments"), new { reason = "Comptage du 23", lines });
        store.Subject = null;
        return answer;
    }

    /// <summary>Someone from finance, or <paramref name="who"/>, decides on it.</summary>
    private static async Task<Answer> DecideAsync(StoreDriver store, (Guid Warehouse, Guid Adjustment) what, string decision = "approve", string who = InventoryHost.Finance)
    {
        store.Subject = who;
        var answer = await store.PostAsync(new($"warehouses/{what.Warehouse}/adjustments/{what.Adjustment}/{decision}"), new { reason = "Recompter" });
        store.Subject = null;
        return answer;
    }

    private static async Task<(decimal Quantity, decimal Value)> HeldAsync(StoreDriver store, Guid item)
    {
        var held = await store.HeldAsync(item);
        return (held.GetProperty("quantity").GetDecimal(), held.GetProperty("value").GetDecimal());
    }

    private static decimal Figure(JsonElement of, string name) => of.GetProperty(name).GetDecimal();

    [Fact]
    public async Task What_is_missing_leaves_only_when_a_second_person_approves()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 5, unitPrice = 4 });

        var submitted = await SubmitAsync(store, store.Store, new { itemId = item, quantity = -2 });

        var line = submitted.Body.GetProperty("lines")[0];
        (Figure(line, "held"), Figure(line, "quantity"), Figure(line, "value"), Figure(submitted.Body, "total")).Should().Be((5m, -2m, -8m, -8m));
        (await HeldAsync(store, item)).Should().Be((5m, 20m), "nothing moves before it is approved");
        (await store.DifferencesAsync()).Should().BeEmpty();
        (await DecideAsync(store, (store.Store, submitted.Id), who: InventoryHost.Storekeeper)).Status.Should().Be(HttpStatusCode.Forbidden);

        (await DecideAsync(store, (store.Store, submitted.Id))).Body.GetProperty("status").GetString().Should().Be("approved");

        (await HeldAsync(store, item)).Should().Be((3m, 12m));
        (await DecideAsync(store, (store.Store, submitted.Id))).Code.Should().Be("inventory.adjustment_not_pending");
        (await store.DifferencesAsync()).Should().BeEmpty();
        (await store.GetAsync(new($"warehouses/{store.Store}/adjustments"))).Body.GetProperty("items").EnumerateArray().Should().ContainSingle()
            .Which.GetProperty("decidedBy").GetString().Should().Be(InventoryHost.Finance);
    }

    [Fact]
    public async Task Whoever_submitted_does_not_approve_whatever_their_role()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 1, unitPrice = 4 });

        var own = await store.PostAsync(new($"warehouses/{store.Store}/adjustments"), new { reason = "Cassé", lines = new[] { new { itemId = item, quantity = -1 } } });

        (await store.PostAsync(new($"warehouses/{store.Store}/adjustments/{own.Id}/approve"), new { })).Code.Should().Be("inventory.adjustment_same_person");
        (await HeldAsync(store, item)).Should().Be((1m, 4m));
    }

    [Fact]
    public async Task A_rejected_adjustment_changes_nothing_and_says_why()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("INJ", Followed.BySerial);
        await store.ReceiveAsync(new { itemId = item, quantity = 1, unitPrice = 450, serials = These("S-1") });
        var submitted = await SubmitAsync(store, store.Store, new { itemId = item, quantity = -1, serials = These("S-1") });

        var rejected = await DecideAsync(store, (store.Store, submitted.Id), "reject");

        (rejected.Body.GetProperty("status").GetString(), rejected.Body.GetProperty("rejectedFor").GetString()).Should().Be(("rejected", "Recompter"));
        (await HeldAsync(store, item)).Should().Be((1m, 450m));
        (await store.IssueAsync(new { itemId = item, quantity = 1, serials = These("S-1") })).Status.Should().Be(HttpStatusCode.Created, "the piece never left");
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task What_was_submitted_is_what_is_posted_or_nothing_is()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 4, unitPrice = 10 });
        var (priced, short_) = (await SubmitAsync(store, store.Store, new { itemId = item, quantity = -1 }), await SubmitAsync(store, store.Store, new { itemId = item, quantity = -4 }));
        await store.IssueAsync(new { itemId = item, quantity = 1 });

        (await DecideAsync(store, (store.Store, short_.Id))).Code.Should().Be("inventory.adjustment_changed", "one of the four is gone");
        await store.ReceiveAsync(new { itemId = item, quantity = 3, unitPrice = 20 });
        (await DecideAsync(store, (store.Store, priced.Id))).Code.Should().Be("inventory.adjustment_changed", "one is worth 15 now, not 10");

        (await HeldAsync(store, item)).Should().Be((6m, 90m));
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Two_approvals_at_once_post_it_once()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 4, unitPrice = 10 });
        var submitted = await SubmitAsync(store, store.Store, new { itemId = item, quantity = -1 });
        store.Subject = InventoryHost.Finance;
        Route approve = new($"warehouses/{store.Store}/adjustments/{submitted.Id}/approve");

        var answers = await Task.WhenAll(store.PostAsync(approve, new { }), store.PostAsync(approve, new { }));

        answers.Select(answer => answer.Status).Order().Should().Equal(HttpStatusCode.OK, HttpStatusCode.Conflict);
        (await HeldAsync(store, item)).Should().Be((3m, 30m));
    }

    [Fact]
    public async Task What_is_found_is_worth_the_average_and_needs_a_cost_when_none_was_held()
    {
        var store = await StoreDriver.StartAsync(host);
        var (known, unknown) = (await store.ItemAsync("FILTRE"), await store.ItemAsync("COURROIE"));
        await store.ReceiveAsync(new { itemId = known, quantity = 3, unitPrice = 10 });

        (await SubmitAsync(store, store.Store, new { itemId = known, quantity = 1, unitCost = 99 })).Code.Should().Be("inventory.adjustment_cost_invalid");
        (await SubmitAsync(store, store.Store, new { itemId = unknown, quantity = 1 })).Code.Should().Be("inventory.adjustment_cost_invalid");
        var found = await SubmitAsync(store, store.Store, new { itemId = known, quantity = 1 }, new { itemId = unknown, quantity = 2, unitCost = 7 });
        await DecideAsync(store, (store.Store, found.Id));

        (await HeldAsync(store, known)).Should().Be((4m, 40m));
        (await HeldAsync(store, unknown)).Should().Be((2m, 14m));

        // Down to none: the row stays, and what is found then needs a cost again.
        await store.IssueAsync(new { itemId = unknown, quantity = 2 });
        (await SubmitAsync(store, store.Store, new { itemId = unknown, quantity = 1 })).Code.Should().Be("inventory.adjustment_cost_invalid");
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Stock_put_right_between_two_bins_keeps_its_value()
    {
        var store = await StoreDriver.StartAsync(host);
        var (here, there) = ((await store.PostAsync(new($"warehouses/{store.Store}/bins"), new { code = "A-01" })).Id, (await store.PostAsync(new($"warehouses/{store.Store}/bins"), new { code = "A-02" })).Id);
        var item = await store.ItemAsync("GRAISSE", Followed.ByLot);
        await store.ReceiveAsync(new { itemId = item, quantity = 2, unitPrice = 5, lot = "L-1", binId = here });

        var moved = await SubmitAsync(store, store.Store, new { itemId = item, quantity = -2, lot = "L-1", binId = here }, new { itemId = item, quantity = 2, lot = "L-1", binId = there });
        moved.Body.GetProperty("lines").EnumerateArray().Select(line => Figure(line, "quantity")).Should().Equal(-2m, 2m);
        await DecideAsync(store, (store.Store, moved.Id));

        (await HeldAsync(store, item)).Should().Be((2m, 10m));
        (await store.HeldAsync(item)).GetProperty("placed").EnumerateArray().Should().ContainSingle().Which.GetProperty("bin").GetString().Should().Be("A-02");
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task The_last_of_an_item_no_longer_in_use_can_be_written_off()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 3, unitPrice = 3.3333m });
        (await store.PostAsync(new($"items/{item}/archive"), new { })).Status.Should().Be(HttpStatusCode.OK);

        (await store.IssueAsync(new { itemId = item, quantity = 1 })).Code.Should().Be("inventory.receipt_item_unusable");
        (await SubmitAsync(store, store.Store, new { itemId = item, quantity = 1 })).Code.Should().Be("inventory.receipt_item_unusable", "more of it is not taken in");
        var gone = await SubmitAsync(store, store.Store, new { itemId = item, quantity = -3 });
        await DecideAsync(store, (store.Store, gone.Id));

        (await HeldAsync(store, item)).Should().Be((0m, 0m));
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Scrapped_parts_leave_quarantine_and_nothing_is_found_there()
    {
        var store = await StoreDriver.StartAsync(host);
        var quarantine = (await store.PostAsync(new("warehouses"), new { siteId = store.Site, name = "Quarantaine", kind = "quarantine" })).Id;
        var item = await store.ItemAsync("INJ", Followed.BySerial);
        await store.PostAsync(new($"warehouses/{quarantine}/worn-parts"), new { workOrderId = store.Order, lines = new[] { new { itemId = item, quantity = 1, condition = "scrap", serials = These("OLD-1") } } });

        (await SubmitAsync(store, quarantine, new { itemId = item, quantity = 1, unitCost = 5, serials = These("OLD-2") })).Code.Should().Be("inventory.store_is_quarantine");
        var scrapped = await SubmitAsync(store, quarantine, new { itemId = item, quantity = -1, serials = These("OLD-1") });
        (await DecideAsync(store, (quarantine, scrapped.Id))).Status.Should().Be(HttpStatusCode.OK);

        var held = (await store.GetAsync(new($"warehouses/{quarantine}/stock"))).Body.GetProperty("items")[0];
        (Figure(held, "quantity"), Figure(held, "value")).Should().Be((0m, 0m));
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_wrong_request_says_why()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 1, unitPrice = 4 });
        Route route = new($"warehouses/{store.Store}/adjustments");

        (await store.PostAsync(route, new { reason = " ", lines = new[] { new { itemId = item, quantity = -1 } } })).Code.Should().Be("inventory.adjustment_reason_invalid");
        (await SubmitAsync(store, store.Store)).Code.Should().Be("inventory.adjustment_lines_invalid");
        (await SubmitAsync(store, store.Store, new { itemId = item, quantity = 0 })).Code.Should().Be("inventory.adjustment_lines_invalid");
        (await SubmitAsync(store, store.Store, new { itemId = item, quantity = -2 })).Code.Should().Be("inventory.stock_short");
        (await SubmitAsync(store, store.Store, new { itemId = item, quantity = -1, unitCost = 4 })).Code.Should().Be("inventory.adjustment_cost_invalid");
        (await DecideAsync(store, (store.Store, Guid.NewGuid()))).Code.Should().Be("inventory.adjustment_not_found");
        (await DecideAsync(store, (store.Store, Guid.NewGuid()), "reject")).Code.Should().Be("inventory.adjustment_not_found");
        store.Subject = InventoryHost.Finance;
        (await store.PostAsync(route, new { reason = "Comptage", lines = new[] { new { itemId = item, quantity = -1 } } })).Status.Should().Be(HttpStatusCode.Forbidden);
    }
}
