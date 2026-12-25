using System.Net;
using System.Text.Json;

namespace Karry.Modules.Inventory.Tests;

/// <summary>What arrives is not always what was sent: missing, damaged or extra goods are written down and settled (US-P5-INV-10, ADR-0060 §6, §7).</summary>
[Trait("Story", "US-P5-INV-10")]
public sealed class TransferDifferenceTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private static readonly string[] Pieces = ["S-1", "S-2", "S-3"];

    private static readonly string[] First = ["s-1"];

    private static readonly string[] Second = ["S-2"];

    private static readonly string[] Outcomes = ["arrived", "returned", "written-off"];

    [Fact]
    public async Task What_is_missing_or_damaged_stays_on_the_road_until_each_part_is_settled()
    {
        var (road, item) = await StockedAsync("FILTRE");
        var transfer = await road.SendAsync(new { itemId = item, quantity = 7 });

        // 7 are worth 10: 4 good ones take 5.7143 and the rest stays on the road.
        var received = await road.ReceiveAsync(transfer, new { line = 0, damaged = 1, missing = 2 });
        Status(received).Should().Be("disputed");
        Line(received).Should().Be((1m, 2m, 3m));
        (await road.HeldInAsync(road.Receiver, item)).Should().Be((4m, 5.7143m));
        (await road.Sender.DifferencesAsync()).Should().BeEmpty();

        var late = await road.SettleAsync(transfer, road.OtherSite, new { line = 0, outcome = "arrived", quantity = 1, reason = " Second camion " });
        Status(late).Should().Be("disputed");
        (await road.HeldInAsync(road.Receiver, item)).Quantity.Should().Be(5m);
        await road.SettleAsync(transfer, road.Sender.Site, new { line = 0, outcome = "returned", quantity = 1, reason = "Resté au dépôt" });
        (await road.HeldInAsync(road.Sender.Store, item)).Quantity.Should().Be(1m);
        (await road.Sender.DifferencesAsync()).Should().BeEmpty();
        var last = await road.SettleAsync(transfer, road.OtherSite, new { line = 0, outcome = "written-off", quantity = 1, reason = "Cassé" });

        Status(last).Should().Be("received");
        Line(last).Should().Be((1m, 2m, 0m));
        var settled = last.Body.GetProperty("settlements").EnumerateArray().ToList();
        settled.Select(one => (one.GetProperty("outcome").GetString(), one.GetProperty("reason").GetString(), one.GetProperty("settledBy").GetString()))
            .Should().Equal(("arrived", "Second camion", InventoryHost.SiteManager), ("returned", "Resté au dépôt", InventoryHost.SiteManager), ("written-off", "Cassé", InventoryHost.SiteManager));
        var (here, there) = (await road.HeldInAsync(road.Sender.Store, item), await road.HeldInAsync(road.Receiver, item));
        (here.Value + there.Value + settled[2].GetProperty("value").GetDecimal()).Should().Be(10m, "nothing of the value is lost in the rounding");
        (await road.Sender.DifferencesAsync()).Should().BeEmpty();
        (await road.SettleAsync(transfer, road.OtherSite, new { line = 0, outcome = "written-off", quantity = 1, reason = "x" })).Code.Should().Be("inventory.transfer_not_disputed");
    }

    [Fact]
    public async Task A_line_that_never_came_puts_nothing_in_the_stock_and_the_others_keep_their_place()
    {
        var (road, item) = await StockedAsync("HUILE");
        var transfer = await road.SendAsync(new { itemId = item, quantity = 3 }, new { itemId = item, quantity = 4 });

        Status(await road.ReceiveAsync(transfer, new { line = 0, missing = 3 }, new { line = 1 })).Should().Be("disputed");
        (await road.HeldInAsync(road.Receiver, item)).Quantity.Should().Be(4m);
        (await road.SettleAsync(transfer, road.OtherSite, new { line = 1, outcome = "arrived", quantity = 1, reason = "x" })).Code.Should().Be("inventory.transfer_settlement_invalid");
        Status(await road.SettleAsync(transfer, road.OtherSite, new { line = 0, outcome = "arrived", quantity = 3, reason = "Arrivé" })).Should().Be("received");
        (await road.HeldInAsync(road.Receiver, item)).Should().Be((7m, 10m));
        (await road.Sender.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Pieces_are_named_when_they_are_missing_and_when_they_are_settled()
    {
        var road = await TransferDriver.StartAsync(host);
        var item = await road.Sender.ItemAsync("INJ", Followed.BySerial);
        await road.Sender.ReceiveAsync(new { itemId = item, quantity = 3, unitPrice = 33.3333m, serials = Pieces });
        var transfer = await road.SendAsync(new { itemId = item, quantity = 3, serials = Pieces });

        (await road.ReceiveAsync(transfer, new { line = 0, missing = 1 })).Code.Should().Be("inventory.transfer_receipt_lines_invalid");
        (await road.ReceiveAsync(transfer, new { line = 0, missing = 1, missingSerials = First, damagedSerials = First, damaged = 1 })).Code.Should().Be("inventory.transfer_receipt_lines_invalid");
        var received = await road.ReceiveAsync(transfer, new { line = 0, missing = 1, missingSerials = First, damaged = 1, damagedSerials = Second });
        received.Body.GetProperty("lines")[0].GetProperty("openSerials").EnumerateArray().Select(one => one.GetString()).Should().Equal("S-1", "S-2");
        (await road.Sender.GetAsync(new($"items/{item}/serials"))).Body.GetProperty("onRoad").GetArrayLength().Should().Be(2);

        (await road.SettleAsync(transfer, road.OtherSite, new { line = 0, outcome = "arrived", quantity = 1, reason = "x" })).Code.Should().Be("inventory.transfer_settlement_invalid");
        (await road.SettleAsync(transfer, road.OtherSite, new { line = 0, outcome = "arrived", quantity = 1, serials = First, reason = "x" })).Status.Should().Be(HttpStatusCode.OK);
        (await road.SettleAsync(transfer, road.OtherSite, new { line = 0, outcome = "arrived", quantity = 1, serials = First, reason = "x" })).Code.Should().Be("inventory.transfer_settlement_invalid");
        Status(await road.SettleAsync(transfer, road.OtherSite, new { line = 0, outcome = "written-off", quantity = 1, serials = Second, reason = "Cassé" })).Should().Be("received");
        (await road.HeldInAsync(road.Receiver, item)).Quantity.Should().Be(2m);
        (await road.Sender.GetAsync(new($"items/{item}/serials"))).Body.GetProperty("onRoad").GetArrayLength().Should().Be(0);
        (await road.Sender.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task What_came_on_top_is_written_down_moves_nothing_and_is_closed_with_a_reason()
    {
        var (road, item) = await StockedAsync("JOINT");
        var transfer = await road.SendAsync(new { itemId = item, quantity = 1 });

        (await road.ReceiveWithAsync(transfer, [new { what = " ", quantity = 1 }], new { line = 0 })).Code.Should().Be("inventory.transfer_extra_invalid");
        (await road.ReceiveWithAsync(transfer, [new { what = "Courroie", quantity = 0 }], new { line = 0 })).Code.Should().Be("inventory.transfer_extra_invalid");
        var received = await road.ReceiveWithAsync(transfer, [new { what = " Courroie ", quantity = 2 }], new { line = 0 });
        Status(received).Should().Be("disputed");
        received.Body.GetProperty("extra")[0].GetProperty("what").GetString().Should().Be("Courroie");
        (await road.Sender.PostAsync(new($"warehouses/{road.Receiver}/archive"), new { })).Code.Should().Be("inventory.warehouse_has_open_transfer");

        Status(await road.SettleAsync(transfer, road.OtherSite, new { outcome = "extra-closed", reason = "Rendu au chauffeur" })).Should().Be("received");
        (await road.HeldInAsync(road.Receiver, item)).Quantity.Should().Be(1m);
        (await road.Sender.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Whoever_sent_or_received_the_goods_does_not_settle_them_nor_does_a_storekeeper()
    {
        var (road, item) = await StockedAsync("VIS");
        var transfer = await road.SendAsync(new { itemId = item, quantity = 2 });
        var lost = new { line = 0, outcome = "written-off", quantity = 1, reason = "Perdu" };
        (await road.SettleAsync(transfer, road.OtherSite, lost)).Code.Should().Be("inventory.transfer_not_disputed");
        await road.ReceiveAsync(transfer, new { line = 0, missing = 1 });

        (await road.SettleAsync(transfer, lost)).Code.Should().Be("inventory.transfer_same_person");
        (await road.SettleAsync(transfer, host.Sites.Add(), lost)).Code.Should().Be("inventory.transfer_not_found");
        road.ActAsKeeperOf(road.OtherSite);
        (await road.SettleAsync(transfer, lost)).Status.Should().Be(HttpStatusCode.Forbidden);
        host.SiteOf.Remove(InventoryHost.Storekeeper);
        road.Sender.Subject = null;
        (await road.SettleAsync(transfer, road.Sender.Site, lost)).Status.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("lost", 1, "x")]
    [InlineData("extra-closed", 1, "x")]
    [InlineData("written-off", 2, "x")]
    [InlineData("written-off", 0, "x")]
    [InlineData("written-off", 1, " ")]
    public async Task What_cannot_be_a_settlement_is_refused(string outcome, decimal quantity, string reason)
    {
        var (road, item) = await StockedAsync("ECROU");
        var transfer = await road.SendAsync(new { itemId = item, quantity = 2 });
        (await road.ReceiveAsync(transfer, new { line = 0, missing = 3 })).Code.Should().Be("inventory.transfer_receipt_lines_invalid");
        (await road.ReceiveAsync(transfer, new { line = 0, damaged = -1 })).Code.Should().Be("inventory.transfer_receipt_lines_invalid");
        await road.ReceiveAsync(transfer, new { line = 0, missing = 1 });

        (await road.SettleAsync(transfer, road.OtherSite, new { line = 0, outcome, quantity, reason })).Code.Should().Be("inventory.transfer_settlement_invalid");
    }

    /// <summary>Whatever is missing and however it is settled, the stores, the road and what was written off add up to what was bought.</summary>
    [Theory]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    public async Task Nothing_is_created_or_lost_over_many_differences(int seed)
    {
        var random = new Random(seed);
        var road = await TransferDriver.StartAsync(host);
        var item = await road.Sender.ItemAsync("GASOIL");
        await road.Sender.ReceiveAsync(new { itemId = item, quantity = 7, unitPrice = 3.3333m }, new { itemId = item, quantity = 6, unitPrice = 1.0001m });
        var bought = await road.HeldInAsync(road.Sender.Store, item);
        var (lostQuantity, lostValue) = (0m, 0m);

        for (var turn = 0; turn < 5; turn++)
        {
            var sent = random.Next(100, 2000) / 1000m;
            var (missing, damaged) = (Part(random, sent / 2), Part(random, sent / 2));
            var transfer = await road.SendAsync(new { itemId = item, quantity = sent });
            var answer = await road.ReceiveAsync(transfer, new { line = 0, missing, damaged });
            while (Line(answer).Open is > 0 and var open)
            {
                var quantity = random.Next(2) == 0 ? open : Part(random, open);
                answer = await road.SettleAsync(transfer, road.OtherSite, new { line = 0, outcome = Outcomes[random.Next(3)], quantity, reason = "x" });
                answer.Status.Should().Be(HttpStatusCode.OK);
                (await road.Sender.DifferencesAsync()).Should().BeEmpty();
            }

            Status(answer).Should().Be("received");
            foreach (var lost in answer.Body.GetProperty("settlements").EnumerateArray().Where(one => one.GetProperty("outcome").GetString() == "written-off"))
            {
                (lostQuantity, lostValue) = (lostQuantity + lost.GetProperty("quantity").GetDecimal(), lostValue + lost.GetProperty("value").GetDecimal());
            }
        }

        var (here, there) = (await road.HeldInAsync(road.Sender.Store, item), await road.HeldInAsync(road.Receiver, item));
        (here.Quantity + there.Quantity + lostQuantity, here.Value + there.Value + lostValue).Should().Be(bought);
    }

    /// <summary>Some of it, to three decimals, never nothing.</summary>
    private static decimal Part(Random random, decimal most) => random.Next(1, (int)(most * 1000) + 1) / 1000m;

    /// <summary>A company whose first store holds 7 of an item, worth 10 in all.</summary>
    private async Task<(TransferDriver Road, Guid Item)> StockedAsync(string code)
    {
        var road = await TransferDriver.StartAsync(host);
        var item = await road.Sender.ItemAsync(code);
        await road.Sender.ReceiveAsync(new { itemId = item, quantity = 4, unitPrice = 1 }, new { itemId = item, quantity = 3, unitPrice = 2 });
        return (road, item);
    }

    private static string? Status(Answer answer) => answer.Body.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String ? status.GetString() : answer.Code;

    private static (decimal Damaged, decimal Missing, decimal Open) Line(Answer answer)
    {
        var line = answer.Body.GetProperty("lines")[0];
        return (line.GetProperty("damaged").GetDecimal(), line.GetProperty("missing").GetDecimal(), line.GetProperty("open").GetDecimal());
    }
}
