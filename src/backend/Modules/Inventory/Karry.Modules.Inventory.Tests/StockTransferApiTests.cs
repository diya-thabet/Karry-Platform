using System.Net;
using System.Text.Json;
using Karry.Modules.Inventory.Domain;

namespace Karry.Modules.Inventory.Tests;

/// <summary>Goods from one store to another, in neither while they are on the road (US-P5-INV-09, INV-10; ADR-0060).</summary>
[Trait("Story", "US-P5-INV-09")]
public sealed class StockTransferApiTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private static readonly string[] Pieces = ["S-1", "S-2", "S-3"];

    private static readonly string[] FirstTwo = ["S-1", "S-2"];

    private static readonly string[] First = ["S-1"];

    [Fact]
    [Trait("Case", "TC-P5-INV-004")]
    public async Task Goods_leave_one_store_are_on_the_road_and_enter_the_other_at_the_same_value()
    {
        var road = await TransferDriver.StartAsync(host);
        var item = await road.Sender.ItemAsync("FILTRE");
        await road.Sender.ReceiveAsync(new { itemId = item, quantity = 3, unitPrice = 10 }, new { itemId = item, quantity = 4, unitPrice = 17 });

        var prepared = await road.PrepareAsync(new { itemId = item, quantity = 3 });
        prepared.Status.Should().Be(HttpStatusCode.Created);
        prepared.Body.GetProperty("number").GetString().Should().MatchRegex("^TR-\\d{4}-0001$");
        prepared.Body.GetProperty("carrier").GetString().Should().Be("Karry");
        prepared.Body.GetProperty("total").ValueKind.Should().Be(JsonValueKind.Null, "it is worth something once it leaves");
        (await road.HeldInAsync(road.Sender.Store, item)).Should().Be((7m, 98m), "nothing moves before it leaves");

        var sent = await road.StepAsync(prepared.Id, TransferStep.Dispatch);
        sent.Body.GetProperty("total").GetDecimal().Should().Be(42m);
        (await road.HeldInAsync(road.Sender.Store, item)).Should().Be((4m, 56m));
        (await road.HeldInAsync(road.Receiver, item)).Should().Be((0m, 0m));
        (await road.Sender.DifferencesAsync()).Should().BeEmpty();

        var received = await road.ReceiveAsync(prepared.Id, new { line = 0 });
        received.Body.GetProperty("status").GetString().Should().Be("received");
        (await road.HeldInAsync(road.Receiver, item)).Should().Be((3m, 42m));
        (await road.Sender.DifferencesAsync()).Should().BeEmpty();
    }

    /// <summary>Whatever is sent and in whatever order it arrives, the two stores and the road hold what was bought, to the last digit.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Nothing_is_created_or_lost_over_many_transfers(int seed)
    {
        var random = new Random(seed);
        var road = await TransferDriver.StartAsync(host);
        var item = await road.Sender.ItemAsync("HUILE");
        await road.Sender.ReceiveAsync(new { itemId = item, quantity = 7, unitPrice = 3.3333m }, new { itemId = item, quantity = 6, unitPrice = 1.0001m });
        var bought = await road.HeldInAsync(road.Sender.Store, item);
        var under = new List<(Guid Id, decimal Quantity, decimal Value)>();

        for (var left = bought.Quantity; left > 0;)
        {
            var quantity = Math.Min(left, random.Next(1, 4000) / 1000m);
            left -= quantity;
            var transfer = await road.SendAsync(new { itemId = item, quantity });
            var worth = (await road.Sender.GetAsync(new($"transfers/{transfer}"))).Body.GetProperty("total").GetDecimal();
            under.Insert(random.Next(under.Count + 1), (transfer, quantity, worth));
            if (random.Next(2) == 0)
            {
                (await road.ReceiveAsync(under[0].Id, new { line = 0 })).Status.Should().Be(HttpStatusCode.OK);
                under.RemoveAt(0);
            }

            var (here, there) = (await road.HeldInAsync(road.Sender.Store, item), await road.HeldInAsync(road.Receiver, item));
            (here.Quantity + there.Quantity + under.Sum(one => one.Quantity), here.Value + there.Value + under.Sum(one => one.Value)).Should().Be(bought);
        }

        (await road.Sender.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_piece_on_the_road_is_found_there_and_received_nowhere_else()
    {
        var road = await TransferDriver.StartAsync(host);
        var item = await road.Sender.ItemAsync("INJ", Followed.BySerial);
        await road.Sender.ReceiveAsync(new { itemId = item, quantity = 3, unitPrice = 33.3333m, serials = Pieces });
        var transfer = await road.SendAsync(new { itemId = item, quantity = 2, serials = FirstTwo });

        var found = (await road.Sender.GetAsync(new($"items/{item}/serials"))).Body;
        found.GetProperty("items").EnumerateArray().Select(one => one.GetProperty("serial").GetString()).Should().Equal("S-3");
        found.GetProperty("onRoad").EnumerateArray().Select(one => (one.GetProperty("serial").GetString(), one.GetProperty("transferId").GetGuid()))
            .Should().Equal(("S-1", transfer), ("S-2", transfer));
        var again = await road.Sender.PostAsync(
            new($"warehouses/{road.Sender.Store}/receipts"), new { supplier = "C", reference = "BL-2", receivedOn = "2026-12-01", lines = new[] { new { itemId = item, quantity = 1, unitPrice = 1, serials = First } } });
        again.Code.Should().Be("inventory.receipt_serial_held");

        (await road.ReceiveAsync(transfer, new { line = 0 })).Status.Should().Be(HttpStatusCode.OK);
        (await road.Sender.GetAsync(new($"items/{item}/serials?number=s-1"))).Body.GetProperty("items")[0].GetProperty("warehouseId").GetGuid().Should().Be(road.Receiver);
        (await road.Sender.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_lot_leaves_its_bin_and_is_put_in_a_bin_of_the_receiver()
    {
        var road = await TransferDriver.StartAsync(host);
        var bin = (await road.Sender.PostAsync(new($"warehouses/{road.Sender.Store}/bins"), new { code = "A-01" })).Id;
        var there = (await road.Sender.PostAsync(new($"warehouses/{road.Receiver}/bins"), new { code = "B-01" })).Id;
        var item = await road.Sender.ItemAsync("GRAISSE", Followed.ByLot);
        await road.Sender.ReceiveAsync(new { itemId = item, quantity = 5, unitPrice = 2, lot = "L-1", binId = bin });

        (await road.PrepareAsync(new { itemId = item, quantity = 2, lot = "L-1" })).Code.Should().Be("inventory.bin_required");
        (await road.PrepareAsync(new { itemId = item, quantity = 2, binId = bin })).Code.Should().Be("inventory.issue_batch_invalid");
        var transfer = await road.SendAsync(new { itemId = item, quantity = 2, lot = "l-1", binId = bin });
        (await road.ReceiveAsync(transfer, new { line = 0 })).Code.Should().Be("inventory.bin_required");
        (await road.ReceiveAsync(transfer, new { line = 0, binId = bin })).Code.Should().Be("inventory.bin_unknown", "that is the sender's bin");
        (await road.ReceiveAsync(transfer, new { line = 0, binId = there })).Status.Should().Be(HttpStatusCode.OK);

        var held = (await road.Sender.GetAsync(new($"warehouses/{road.Receiver}/stock"))).Body.GetProperty("items")[0];
        held.GetProperty("placed")[0].GetProperty("bin").GetString().Should().Be("B-01");
        held.GetProperty("lots")[0].GetProperty("lot").GetString().Should().Be("L-1");
        (await road.Sender.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task What_the_store_does_not_hold_does_not_leave_and_the_transfer_stays_prepared()
    {
        var road = await TransferDriver.StartAsync(host);
        var item = await road.Sender.ItemAsync("COURROIE");
        await road.Sender.ReceiveAsync(new { itemId = item, quantity = 1, unitPrice = 5 });

        // Nothing is reserved: preparing more than there is, is allowed.
        var transfer = (await road.PrepareAsync(new { itemId = item, quantity = 2 })).Id;
        (await road.StepAsync(transfer, TransferStep.Dispatch)).Code.Should().Be("inventory.stock_short");
        (await road.HeldInAsync(road.Sender.Store, item)).Should().Be((1m, 5m));

        await road.Sender.ReceiveAsync(new { itemId = item, quantity = 1, unitPrice = 5 });
        (await road.StepAsync(transfer, TransferStep.Dispatch)).Status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Each_step_is_taken_once_and_in_order()
    {
        var road = await TransferDriver.StartAsync(host);
        var item = await road.Sender.ItemAsync("JOINT");
        await road.Sender.ReceiveAsync(new { itemId = item, quantity = 10, unitPrice = 1 });
        var cancelled = (await road.PrepareAsync(new { itemId = item, quantity = 1 })).Id;
        var transfer = (await road.PrepareAsync(new { itemId = item, quantity = 1 }, new { itemId = item, quantity = 2 })).Id;

        (await road.StepAsync(cancelled, TransferStep.Cancel)).Body.GetProperty("status").GetString().Should().Be("cancelled");
        (await road.StepAsync(cancelled, TransferStep.Dispatch)).Code.Should().Be("inventory.transfer_not_prepared");
        (await road.ReceiveAsync(transfer, new { line = 0 }, new { line = 1 })).Code.Should().Be("inventory.transfer_not_on_road");
        var both = await Task.WhenAll(road.StepAsync(transfer, TransferStep.Dispatch), road.StepAsync(transfer, TransferStep.Dispatch));
        both.Select(answer => answer.Status).Order().Should().Equal(HttpStatusCode.OK, HttpStatusCode.Conflict);
        (await road.StepAsync(transfer, TransferStep.Cancel)).Code.Should().Be("inventory.transfer_not_prepared");
        (await road.ReceiveAsync(transfer, new { line = 0 })).Code.Should().Be("inventory.transfer_receipt_lines_invalid");
        (await road.ReceiveAsync(transfer, new { line = 0 }, new { line = 0 })).Code.Should().Be("inventory.transfer_receipt_lines_invalid");
        var twice = await Task.WhenAll(road.ReceiveAsync(transfer, new { line = 1 }, new { line = 0 }), road.ReceiveAsync(transfer, new { line = 0 }, new { line = 1 }));
        twice.Select(answer => answer.Status).Order().Should().Equal(HttpStatusCode.OK, HttpStatusCode.Conflict);
        (await road.HeldInAsync(road.Receiver, item)).Should().Be((3m, 3m));
        var listed = (await road.Sender.GetAsync(new($"transfers?warehouseId={road.Receiver}"))).Body.GetProperty("items").EnumerateArray();
        listed.Select(one => one.GetProperty("id").GetGuid()).Should().Equal(transfer, cancelled);
    }

    [Fact]
    public async Task An_item_no_longer_in_use_still_arrives_but_does_not_leave()
    {
        var road = await TransferDriver.StartAsync(host);
        var item = await road.Sender.ItemAsync("VIEUX");
        await road.Sender.ReceiveAsync(new { itemId = item, quantity = 2, unitPrice = 5 });
        var transfer = await road.SendAsync(new { itemId = item, quantity = 1 });
        var late = (await road.PrepareAsync(new { itemId = item, quantity = 1 })).Id;
        (await road.Sender.PostAsync(new($"items/{item}/archive"), new { })).Status.Should().Be(HttpStatusCode.OK);

        (await road.ReceiveAsync(transfer, new { line = 0 })).Status.Should().Be(HttpStatusCode.OK);
        (await road.StepAsync(late, TransferStep.Dispatch)).Code.Should().Be("inventory.receipt_item_unusable");
    }

    [Fact]
    public async Task A_store_with_goods_to_come_or_to_leave_is_not_archived()
    {
        var road = await TransferDriver.StartAsync(host);
        var item = await road.Sender.ItemAsync("VIS");
        var transfer = (await road.PrepareAsync(new { itemId = item, quantity = 1 })).Id;

        (await road.Sender.PostAsync(new($"warehouses/{road.Receiver}/archive"), new { })).Code.Should().Be("inventory.warehouse_has_open_transfer");
        (await road.Sender.PostAsync(new($"warehouses/{road.Sender.Store}/archive"), new { })).Code.Should().Be("inventory.warehouse_has_open_transfer");
        await road.StepAsync(transfer, TransferStep.Cancel);
        (await road.Sender.PostAsync(new($"warehouses/{road.Receiver}/archive"), new { })).Status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Stores_in_two_currencies_exchange_nothing_and_goods_on_the_road_wait_when_a_currency_changes()
    {
        var road = await TransferDriver.StartAsync(host);
        var item = await road.Sender.ItemAsync("POMPE");
        await road.Sender.ReceiveAsync(new { itemId = item, quantity = 2, unitPrice = 5 });
        var prepared = (await road.PrepareAsync(new { itemId = item, quantity = 1 })).Id;
        var transfer = await road.SendAsync(new { itemId = item, quantity = 1 });

        host.Sites.Currencies[road.OtherSite] = "XOF";
        (await road.PrepareAsync(new { itemId = item, quantity = 1 })).Code.Should().Be("inventory.transfer_currency_differs");
        (await road.StepAsync(prepared, TransferStep.Dispatch)).Code.Should().Be("inventory.transfer_currency_differs");
        (await road.ReceiveAsync(transfer, new { line = 0 })).Code.Should().Be("inventory.stock_currency_changed");
        host.Sites.Currencies.Remove(road.OtherSite);
        (await road.ReceiveAsync(transfer, new { line = 0 })).Status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task What_cannot_be_a_transfer_is_refused()
    {
        var road = await TransferDriver.StartAsync(host);
        var item = await road.Sender.ItemAsync("ECROU");
        var quarantine = await road.AddStoreAsync(new("Rebut", "quarantine"));
        var line = new { itemId = item, quantity = 1 };

        (await road.PrepareToAsync(road.Sender.Store, line)).Code.Should().Be("inventory.transfer_same_store");
        (await road.PrepareToAsync(quarantine, line)).Code.Should().Be("inventory.transfer_destination_unusable");
        (await road.PrepareToAsync(Guid.NewGuid(), line)).Code.Should().Be("inventory.transfer_destination_unusable");
        (await road.PrepareAsync()).Code.Should().Be("inventory.transfer_lines_invalid");
        (await road.PrepareAsync(new { itemId = item, quantity = 0 })).Code.Should().Be("inventory.receipt_quantity_invalid");
        (await road.PrepareAsync(new { itemId = Guid.NewGuid(), quantity = 1 })).Code.Should().Be("inventory.receipt_item_unusable");
        var (from, to) = (road.Sender.Store, road.Receiver);
        (await road.Sender.PostAsync(new("transfers"), new { fromWarehouseId = from, toWarehouseId = to, expectedOn = "2020-01-01", lines = new[] { line } }))
            .Code.Should().Be("inventory.transfer_expected_invalid");
        (await road.Sender.PostAsync(new("transfers"), new { fromWarehouseId = from, toWarehouseId = to, expectedOn = "2099-01-01", note = new string('x', 501), lines = new[] { line } }))
            .Code.Should().Be("inventory.transfer_header_invalid");
        host.OneStorePlan.Add(road.Sender.Company);
        (await road.PrepareAsync(line)).Status.Should().Be(HttpStatusCode.Forbidden);
    }

    /// <summary>The two storekeepers share the test subject, so this test is the only one of the class that sets its site.</summary>
    [Fact]
    public async Task Each_storekeeper_does_their_side_and_sees_nothing_of_the_others_stock()
    {
        var road = await TransferDriver.StartAsync(host);
        var item = await road.Sender.ItemAsync("BATTERIE");
        await road.Sender.ReceiveAsync(new { itemId = item, quantity = 5, unitPrice = 5 });
        road.ActAsKeeperOf(road.Sender.Site);
        var destinations = (await road.Sender.GetAsync(new($"warehouses/{road.Sender.Store}/transfer-destinations"))).Body.GetProperty("items").EnumerateArray();
        destinations.Select(one => (one.GetProperty("id").GetGuid(), one.GetProperty("name").GetString())).Should().Equal((road.Receiver, "Carrière B"));
        var transfer = await road.SendAsync(new { itemId = item, quantity = 1 });
        (await road.ReceiveAsync(transfer, new { line = 0 })).Code.Should().Be("inventory.stock_forbidden");
        var waiting = (await road.PrepareAsync(new { itemId = item, quantity = 1 })).Id;

        road.ActAsKeeperOf(road.OtherSite);
        (await road.StepAsync(waiting, TransferStep.Dispatch)).Code.Should().Be("inventory.transfer_forbidden");
        (await road.StepAsync(waiting, TransferStep.Cancel)).Code.Should().Be("inventory.transfer_forbidden");
        (await road.Sender.GetAsync(new($"warehouses/{road.Sender.Store}/stock"))).Status.Should().Be(HttpStatusCode.NotFound);
        var seen = (await road.Sender.GetAsync(new($"transfers/{transfer}"))).Body;
        (seen.GetProperty("fromName").GetString(), seen.GetProperty("siteId").GetGuid()).Should().Be(("Magasin", road.OtherSite));
        (await road.ReceiveAsync(transfer, new { line = 0 })).Status.Should().Be(HttpStatusCode.OK);

        road.ActAsKeeperOf(host.Sites.Add());
        (await road.Sender.GetAsync(new($"transfers/{transfer}"))).Code.Should().Be("inventory.transfer_not_found");
        (await road.Sender.GetAsync(new($"transfers?warehouseId={road.Receiver}"))).Status.Should().Be(HttpStatusCode.NotFound);
        host.SiteOf.Remove(InventoryHost.Storekeeper);
    }

    [Fact]
    public void Each_step_is_an_event_of_the_company_ledger() =>
        new[] { typeof(TransferPrepared), typeof(TransferCancelled), typeof(TransferDispatched), typeof(TransferReceived), typeof(TransferSettled) }
            .Should().OnlyContain(type => type.GetCustomAttributes(typeof(Karry.SharedKernel.Domain.AuditSubjectAttribute), false).Length == 1);
}
