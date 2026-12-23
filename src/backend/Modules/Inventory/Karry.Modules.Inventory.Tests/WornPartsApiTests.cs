using System.Net;
using System.Text.Json;
using Karry.BuildingBlocks.Outbox;
using Karry.Modules.Inventory.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Inventory.Tests;

/// <summary>Worn parts taken off a machine and kept in a quarantine store (US-P5-INV-06 AC1, ADR-0058 §7).</summary>
[Trait("Story", "US-P5-INV-06")]
public sealed class WornPartsApiTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private static string[] These(params string[] serials) => serials;

    private static async Task<Guid> QuarantineAsync(StoreDriver store) =>
        (await store.PostAsync(new("warehouses"), new { siteId = store.Site, name = "Quarantaine", kind = "quarantine" })).Id;

    private static Task<Answer> TakeAsync(StoreDriver store, Guid quarantine, params object[] lines) =>
        store.PostAsync(new($"warehouses/{quarantine}/worn-parts"), new { workOrderId = store.Order, note = "Vidange", lines });

    private static async Task<JsonElement> HeldAsync(StoreDriver store, Guid quarantine) =>
        (await store.GetAsync(new($"warehouses/{quarantine}/stock"))).Body.GetProperty("items").EnumerateArray().Should().ContainSingle().Which;

    [Fact]
    public async Task A_worn_part_is_in_quarantine_at_no_value_and_the_part_issued_can_still_come_back()
    {
        var store = await StoreDriver.StartAsync(host);
        var quarantine = await QuarantineAsync(store);
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 2, unitPrice = 5 });
        var issue = (await store.IssueAsync(new { itemId = item, quantity = 2 })).Id;

        var worn = await TakeAsync(store, quarantine, new { itemId = item, quantity = 1, condition = "scrap" });
        var back = await store.ReturnAsync(issue, new { line = 0, quantity = 2 });

        back.Body.GetProperty("total").GetDecimal().Should().Be(10m, "a worn part is not the part that was issued");
        var held = await HeldAsync(store, quarantine);
        (held.GetProperty("quantity").GetDecimal(), held.GetProperty("value").GetDecimal()).Should().Be((1m, 0m));
        var listed = (await store.GetAsync(new($"warehouses/{quarantine}/worn-parts"))).Body.GetProperty("items").EnumerateArray().Should().ContainSingle().Which;
        (listed.GetProperty("id").GetGuid(), listed.GetProperty("workOrderId").GetGuid(), listed.GetProperty("lines")[0].GetProperty("condition").GetString())
            .Should().Be((worn.Id, store.Order, "scrap"));
        (await store.DifferencesAsync()).Should().BeEmpty();
        await host.Services.GetRequiredService<OutboxDispatcher<InventoryDbContext>>().DispatchPendingAsync(1000, TestContext.Current.CancellationToken);
        host.Targets.Told.Where(told => told.WorkOrderId == store.Order).Sum(told => told.Total).Should().Be(0m, "the issue and its return, and nothing for the worn part");
        host.Targets.Told.Should().NotContain(told => told.IssueId == worn.Id);
    }

    [Fact]
    public async Task A_worn_piece_was_never_in_stock_and_is_taken_in_once()
    {
        var store = await StoreDriver.StartAsync(host);
        var quarantine = await QuarantineAsync(store);
        var item = await store.ItemAsync("INJ", Followed.BySerial);
        await store.ReceiveAsync(new { itemId = item, quantity = 1, unitPrice = 450, serials = These("NEW-1") });

        (await TakeAsync(store, quarantine, new { itemId = item, quantity = 1, condition = "refurbish" })).Code.Should().Be("inventory.receipt_serials_invalid", "the piece is not named");
        (await TakeAsync(store, quarantine, new { itemId = item, quantity = 1, condition = "refurbish", serials = These("OLD-1") })).Status.Should().Be(HttpStatusCode.Created);
        (await TakeAsync(store, quarantine, new { itemId = item, quantity = 1, condition = "refurbish", serials = These("old-1") })).Code.Should().Be("inventory.receipt_serial_held");
        (await TakeAsync(store, quarantine, new { itemId = item, quantity = 1, condition = "refurbish", serials = These("NEW-1") })).Code.Should().Be("inventory.receipt_serial_held", "that piece is on the shelf");
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_worn_lot_is_put_in_its_bin()
    {
        var store = await StoreDriver.StartAsync(host);
        var quarantine = await QuarantineAsync(store);
        var bin = (await store.PostAsync(new($"warehouses/{quarantine}/bins"), new { code = "Q-01" })).Id;
        var item = await store.ItemAsync("GRAISSE", Followed.ByLot);

        (await TakeAsync(store, quarantine, new { itemId = item, quantity = 2, condition = "scrap", lot = "L-1" })).Code.Should().Be("inventory.bin_required");
        (await TakeAsync(store, quarantine, new { itemId = item, quantity = 2, condition = "scrap", lot = "L-1", binId = bin })).Status.Should().Be(HttpStatusCode.Created);

        (await HeldAsync(store, quarantine)).GetProperty("placed")[0].GetProperty("quantity").GetDecimal().Should().Be(2m);
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Worn_parts_come_in_late_and_from_a_machine_out_of_service_but_of_the_company()
    {
        var store = await StoreDriver.StartAsync(host);
        var quarantine = await QuarantineAsync(store);
        var item = await store.ItemAsync("FILTRE");
        var line = new[] { new { itemId = item, quantity = 1, condition = "scrap" } };
        var (closed, scrapped) = (host.Targets.AddWorkOrder(host.Targets.AddMachine(), open: false), host.Targets.AddMachine(disposed: true));
        Route route = new($"warehouses/{quarantine}/worn-parts");

        (await store.PostAsync(route, new { workOrderId = closed, lines = line })).Status.Should().Be(HttpStatusCode.Created);
        (await store.PostAsync(route, new { assetId = scrapped, lines = line })).Status.Should().Be(HttpStatusCode.Created);
        (await store.PostAsync(route, new { workOrderId = Guid.NewGuid(), lines = line })).Code.Should().Be("inventory.worn_origin_invalid");
        (await store.PostAsync(route, new { assetId = Guid.NewGuid(), lines = line })).Code.Should().Be("inventory.worn_origin_invalid");
        (await store.PostAsync(route, new { workOrderId = closed, assetId = scrapped, lines = line })).Code.Should().Be("inventory.worn_origin_invalid");
        (await store.PostAsync(route, new { assetId = scrapped, note = new string('n', 501), lines = line })).Code.Should().Be("inventory.worn_origin_invalid");
    }

    [Fact]
    public async Task Worn_parts_have_a_condition_and_are_taken_in_by_those_who_issue()
    {
        var store = await StoreDriver.StartAsync(host);
        var quarantine = await QuarantineAsync(store);
        var item = await store.ItemAsync("FILTRE");

        (await TakeAsync(store, quarantine)).Code.Should().Be("inventory.worn_lines_invalid");
        (await TakeAsync(store, quarantine, new { itemId = item, quantity = 1, condition = "new" })).Code.Should().Be("inventory.worn_lines_invalid");
        (await TakeAsync(store, quarantine, new { itemId = item, quantity = 0, condition = "scrap" })).Code.Should().Be("inventory.receipt_quantity_invalid");
        store.Subject = InventoryHost.Finance;
        (await TakeAsync(store, quarantine, new { itemId = item, quantity = 1, condition = "scrap" })).Status.Should().Be(HttpStatusCode.Forbidden);
        store.Subject = InventoryHost.Storekeeper;
        (await TakeAsync(store, quarantine, new { itemId = item, quantity = 1, condition = "scrap" })).Status.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_quarantine_store_takes_worn_parts_only_and_no_other_store_takes_them()
    {
        var store = await StoreDriver.StartAsync(host);
        var quarantine = await QuarantineAsync(store);
        var item = await store.ItemAsync("FILTRE");
        var bought = new[] { new { itemId = item, quantity = 1, unitPrice = 5 } };
        await TakeAsync(store, quarantine, new { itemId = item, quantity = 1, condition = "refurbish" });

        (await TakeAsync(store, store.Store, new { itemId = item, quantity = 1, condition = "scrap" })).Code.Should().Be("inventory.worn_parts_need_quarantine");
        (await store.PostAsync(new($"warehouses/{quarantine}/receipts"), new { supplier = "Comptoir", reference = "BL-1", receivedOn = "2026-12-01", lines = bought })).Code.Should().Be("inventory.store_is_quarantine");
        (await store.PostAsync(new($"warehouses/{quarantine}/openings"), new { lines = bought })).Code.Should().Be("inventory.store_is_quarantine");
        (await store.PostAsync(new($"warehouses/{quarantine}/issues"), new { workOrderId = store.Order, lines = new[] { new { itemId = item, quantity = 1 } } })).Code.Should().Be("inventory.store_is_quarantine");
    }
}
