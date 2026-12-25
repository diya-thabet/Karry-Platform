using System.Text.Json;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Inventory.Infrastructure;
using Karry.SharedKernel.Identity;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Inventory.Tests;

/// <summary>What a store tablet downloads (US-P5-INV-05 AC4, ADR-0059 §9): its site's stores, the items and what is held, never a cost.</summary>
[Trait("Story", "US-P5-INV-05")]
public sealed class StoreTabletSyncTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static string[] These(params string[] serials) => serials;

    private async Task<IReadOnlyDictionary<string, SyncDelta>> PulledAsync(Guid company, Guid site, DateTimeOffset? since = null, string role = DeviceRoles.Store)
    {
        await using var services = host.Services.CreateAsyncScope();
        services.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(company));
        var source = services.ServiceProvider.GetServices<ISyncSource>().Single(one => one.GetType().Name == "StoreTabletSync");
        var deltas = await source.ChangesAsync(new SyncScope(Guid.CreateVersion7(), site) { Role = role }, since, TestContext.Current.CancellationToken);
        return deltas.ToDictionary(delta => delta.Name);
    }

    private static StockSyncRow HeldOf(SyncDelta stock, Guid item) => stock.Upserts.Cast<StockSyncRow>().Single(row => row.ItemId == item);

    [Fact]
    public async Task A_store_tablet_gets_the_stores_of_its_site_the_items_and_what_is_held_without_a_cost()
    {
        var store = await StoreDriver.StartAsync(host);
        var bin = (await store.PostAsync(new($"warehouses/{store.Store}/bins"), new { code = "A-01" })).Id;
        var oil = await store.ItemAsync("OIL-01", Followed.ByLot);
        var pump = await store.ItemAsync("INJ-01", Followed.BySerial);
        await store.ReceiveAsync(
            new { itemId = oil, quantity = 2.5m, unitPrice = 7777, lot = "L-1", binId = bin },
            new { itemId = pump, quantity = 2, unitPrice = 7777, serials = These("SN-1", "SN-2"), binId = bin });
        await store.PostAsync(new("warehouses"), new { siteId = store.Site, name = "Quarantaine", kind = "quarantine" });
        await store.PostAsync(new("warehouses"), new { siteId = host.Sites.Add(), name = "Ailleurs", kind = "site" });

        var pulled = await PulledAsync(store.Company, store.Site);

        pulled["stores"].Replace.Should().BeTrue();
        var only = pulled["stores"].Upserts.Cast<StoreSyncRow>().Should().ContainSingle("not the quarantine, nor another site's").Which;
        (only.Id, only.Kind, only.Bins.Single().Code).Should().Be((store.Store, "site", "A-01"));
        pulled["stockItems"].Upserts.Cast<StockItemSyncRow>().Select(row => (row.Code, row.Tracking)).Should().Equal(("INJ-01", "serial"), ("OIL-01", "lot"));
        var (oils, pumps) = (HeldOf(pulled["stock"], oil), HeldOf(pulled["stock"], pump));
        (oils.Quantity, oils.Lots.Single(), oils.Placed.Single()).Should().Be(("2.5", new LotSyncRow("L-1", "2.5"), new PlacedSyncRow(bin, "L-1", "2.5")));
        pumps.Serials.Should().Equal(new SerialSyncRow("SN-1", bin), new SerialSyncRow("SN-2", bin));
        JsonSerializer.Serialize(pulled.Values.SelectMany(delta => delta.Upserts), Web).Should().NotContain("7777", "what stock costs never goes to a tablet");
    }

    [Fact]
    public async Task A_later_pull_brings_only_what_moved_and_drops_what_ran_out()
    {
        var store = await StoreDriver.StartAsync(host);
        var (kept, moved, gone, retired) = (await store.ItemAsync("AAA-01"), await store.ItemAsync("BBB-01"), await store.ItemAsync("CCC-01"), await store.ItemAsync("DDD-01"));
        await store.ReceiveAsync(new { itemId = kept, quantity = 5, unitPrice = 4 }, new { itemId = moved, quantity = 5, unitPrice = 4 }, new { itemId = gone, quantity = 1, unitPrice = 4 });
        var first = await PulledAsync(store.Company, store.Site);
        var since = DateTimeOffset.UtcNow;

        await store.IssueAsync(new { itemId = moved, quantity = 2 }, new { itemId = gone, quantity = 1 });
        await store.PostAsync(new($"items/{retired}/archive"), new { });
        var later = await PulledAsync(store.Company, store.Site, since);

        first["stock"].Upserts.Should().HaveCount(3);
        later["stock"].Upserts.Cast<StockSyncRow>().Select(row => (row.ItemId, row.Quantity)).Should().Equal((moved, "3"));
        later["stock"].Removes.Should().Equal(HeldOf(first["stock"], gone).Id);
        (later["stockItems"].Upserts.Count, later["stockItems"].Removes.Single()).Should().Be((0, retired));
        later["stores"].Upserts.Should().ContainSingle("the stores come whole each time");
    }

    [Fact]
    public async Task A_later_pull_brings_what_was_put_in_another_bin_though_no_quantity_moved()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FILTRE");
        var still = await store.ItemAsync("COURROIE");
        await store.ReceiveAsync(new { itemId = item, quantity = 5, unitPrice = 3 }, new { itemId = still, quantity = 5, unitPrice = 3 });
        var bin = (await store.PostAsync(new($"warehouses/{store.Store}/bins"), new { code = "A-01" })).Id;
        var since = DateTimeOffset.UtcNow;
        _ = (await store.PostAsync(new($"warehouses/{store.Store}/bin-moves"), new { lines = new[] { new { itemId = item, quantity = 2, toBinId = bin } } })).Id;

        var stock = (await PulledAsync(store.Company, store.Site, since))["stock"];

        var held = stock.Upserts.Cast<StockSyncRow>().Should().ContainSingle().Which;
        (held.ItemId, held.Quantity).Should().Be((item, "5"));
        held.Placed.Should().Equal(new PlacedSyncRow(bin, null, "2"));
    }

    [Fact]
    public async Task An_archived_store_leaves_the_tablet_and_a_restored_one_is_not_empty()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FIL-01");
        await store.ReceiveAsync(new { itemId = item, quantity = 5, unitPrice = 4 });
        await store.PostAsync(new($"warehouses/{store.Store}/archive"), new { });

        var archived = await PulledAsync(store.Company, store.Site);
        await store.PostAsync(new($"warehouses/{store.Store}/restore"), new { });
        var restored = await PulledAsync(store.Company, store.Site, DateTimeOffset.UtcNow);

        archived["stores"].Upserts.Should().BeEmpty();
        HeldOf(archived["stock"], item).Quantity.Should().Be("5", "it is kept for when the store comes back");
        restored["stores"].Upserts.Should().ContainSingle();
    }

    [Fact]
    public async Task Other_tablets_and_other_companies_get_none_of_it()
    {
        var store = await StoreDriver.StartAsync(host);
        await store.ReceiveAsync(new { itemId = await store.ItemAsync("FIL-01"), quantity = 5, unitPrice = 4 });
        var other = await StoreDriver.StartAsync(host);

        (await PulledAsync(store.Company, store.Site, role: DeviceRoles.Field)).Should().BeEmpty();
        (await PulledAsync(store.Company, store.Site, role: DeviceRoles.Weighbridge)).Should().BeEmpty();
        (await PulledAsync(other.Company, store.Site)).Values.SelectMany(delta => delta.Upserts).Should().BeEmpty();
    }
}
