using System.Net;
using Karry.BuildingBlocks.Sync;

namespace Karry.Modules.Inventory.Tests;

/// <summary>A pack is worth the same number of pieces when it is posted as when someone counted it (US-P5-INV-02; ADR-0057 §7, ADR-0060 §5).</summary>
[Trait("Story", "US-P5-INV-02")]
public sealed class PackSizeTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private static readonly object Twelve = new { name = "Carton", quantity = 12 };

    private static readonly object Ten = new { name = "Carton", quantity = 10 };

    private static readonly object Pallet = new { name = "Palette", quantity = 480 };

    [Fact]
    public async Task What_leaves_is_what_was_counted_when_the_transfer_was_prepared()
    {
        var road = await TransferDriver.StartAsync(host);
        var item = await road.Sender.ItemAsync("FIL-01");
        await PackAsync(road.Sender, item, Twelve);
        var transfer = await road.PrepareAsync(new { itemId = item, quantity = 2, pack = "Carton" });
        (await PackAsync(road.Sender, item, Ten)).Status.Should().Be(HttpStatusCode.OK, "it never had stock");
        await road.Sender.ReceiveAsync(new { itemId = item, quantity = 100, unitPrice = 3 });

        var sent = await road.StepAsync(transfer.Id, TransferStep.Dispatch);

        sent.Body.GetProperty("total").GetDecimal().Should().Be(72m, "two cartons were 24 pieces when they were prepared");
        (await road.HeldInAsync(road.Sender.Store, item)).Should().Be((76m, 228m));
        await road.ReceiveAsync(transfer.Id, new { line = 0 });
        (await road.HeldInAsync(road.Receiver, item)).Should().Be((24m, 72m));
        (await road.Sender.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Once_an_item_has_had_stock_its_packs_keep_their_size_and_new_ones_may_be_added()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FIL-01");
        await PackAsync(store, item, Twelve);
        await store.ReceiveAsync(new { itemId = item, quantity = 1, pack = "Carton", unitPrice = 3 });

        (await PackAsync(store, item, Ten)).Code.Should().Be("inventory.item_packs_stocked");
        (await PackAsync(store, item)).Code.Should().Be("inventory.item_packs_stocked", "a pack someone has signed with is not taken away");
        (await PackAsync(store, item, Pallet, Twelve)).Status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_delivery_signed_on_the_tablet_fixes_the_packs_before_anyone_gives_its_price()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FIL-01");
        await PackAsync(store, item, Twelve);
        var tablet = new StoreTablet(host, store);

        (await tablet.DeliverAsync(tablet.Delivery(StoreTablet.Line(item, 6)))).Should().BeOfType<HandlerOutcome.Accepted>();

        (await PackAsync(store, item, Ten)).Code.Should().Be("inventory.item_packs_stocked");
    }

    /// <summary>The filter is counted in these packs and no others.</summary>
    private static Task<Answer> PackAsync(StoreDriver store, Guid item, params object[] packs) =>
        store.PutAsync(new($"items/{item}"), new { code = "FIL-01", name = "FIL-01", category = "spare-part", unit = "pcs", packs });
}
