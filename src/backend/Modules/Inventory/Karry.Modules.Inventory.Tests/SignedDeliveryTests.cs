using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Sync;

namespace Karry.Modules.Inventory.Tests;

/// <summary>
/// Goods signed for on the store tablet (US-P5-INV-04 AC1, AC2; ADR-0059 §11): kept whatever is off, in no stock until
/// someone gives the prices, and then received as any other goods.
/// </summary>
[Trait("Story", "US-P5-INV-04")]
public sealed class SignedDeliveryTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private static string[] These(params string[] serials) => serials;

    private static Guid IdOf(JsonObject record) => Guid.Parse(record["deliveryId"]!.GetValue<string>());

    private static async Task<IReadOnlyList<JsonElement>> InStoreAsync(StoreDriver store, string what) =>
        [.. (await store.GetAsync(new($"warehouses/{store.Store}/{what}"))).Body.GetProperty("items").EnumerateArray()];

    private static async Task<JsonElement> OnlyAsync(StoreDriver store) => (await InStoreAsync(store, "signed-deliveries")).Should().ContainSingle().Which;

    private static Task<Answer> PriceAsync(StoreDriver store, Guid delivery, params object[] lines) =>
        store.PostAsync(new($"warehouses/{store.Store}/signed-deliveries/{delivery}/post"), new { lines });

    private static Task<Answer> CloseAsync(StoreDriver store, Guid delivery, string reason) =>
        store.PostAsync(new($"warehouses/{store.Store}/signed-deliveries/{delivery}/close"), new { reason });

    private async Task<(StoreDriver Store, StoreTablet Tablet, Guid Item)> StartAsync(Followed followed = Followed.Not)
    {
        var store = await StoreDriver.StartAsync(host);
        return (store, new StoreTablet(host, store), await store.ItemAsync("FIL-01", followed));
    }

    private static async Task<Guid> SignedForAsync(StoreTablet tablet, JsonObject record)
    {
        (await tablet.DeliverAsync(record)).Should().Be(new HandlerOutcome.Accepted(IdOf(record)));
        return IdOf(record);
    }

    [Fact]
    public async Task A_delivery_waits_out_of_the_stock_and_is_kept_once_however_often_it_is_sent()
    {
        var (store, tablet, item) = await StartAsync();
        var record = tablet.Delivery(StoreTablet.Line(item, 6));
        var payload = tablet.SinglePayloadOf(record);

        (await tablet.UploadAsync(payload)).Should().Be(new HandlerOutcome.Accepted(IdOf(record)));
        (await tablet.UploadAsync(payload)).Should().Be(new HandlerOutcome.Accepted(IdOf(record)));
        (await tablet.DeliverAsync(record)).Should().Be(new HandlerOutcome.Rejected("inventory.delivery_record_exists", false), "the same ID signed again is another record");

        var waiting = await OnlyAsync(store);
        (waiting.GetProperty("status").GetString(), waiting.GetProperty("supplier").GetString(), waiting.GetProperty("reference").GetString(), waiting.GetProperty("signer").GetProperty("name").GetString())
            .Should().Be(("open", "Comptoir du Sud", "BL-77", "Sami Magasinier"));
        (await InStoreAsync(store, "stock")).Should().BeEmpty("nobody knows yet what it is worth");
        (await InStoreAsync(store, "receipts")).Should().BeEmpty();
    }

    [Fact]
    public async Task Once_priced_it_is_received_once_at_those_prices_on_the_day_it_was_signed_for()
    {
        var (store, tablet, item) = await StartAsync();
        await store.ReceiveAsync(new { itemId = item, quantity = 2, unitPrice = 10 });
        var record = tablet.Delivery(StoreTablet.Line(item, 6));
        record["at"] = "2026-03-31T23:30:00.000Z";
        var id = await SignedForAsync(tablet, record);

        var priced = await PriceAsync(store, id, new { line = 0, unitPrice = 14 });

        (priced.Status, priced.Body.GetProperty("status").GetString()).Should().Be((HttpStatusCode.OK, "posted"));
        (await PriceAsync(store, id, new { line = 0, unitPrice = 14 })).Code.Should().Be("inventory.waiting_delivery_not_open");
        var held = await store.HeldAsync(item);
        (held.GetProperty("quantity").GetDecimal(), held.GetProperty("averageCost").GetDecimal()).Should().Be((8m, 13m));
        var receipt = (await InStoreAsync(store, "receipts")).Should().ContainSingle(one => one.GetProperty("signedDeliveryId").ValueKind == JsonValueKind.String).Which;
        (receipt.GetProperty("signedDeliveryId").GetGuid(), receipt.GetProperty("id").GetGuid()).Should().Be((id, priced.Body.GetProperty("receiptId").GetGuid()));
        receipt.GetProperty("header").GetProperty("receivedOn").GetString().Should().Be("2026-04-01", "it was after midnight on the site");
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_line_is_priced_once_each_and_a_refused_price_posts_nothing()
    {
        var (store, tablet, item) = await StartAsync();
        var other = await store.ItemAsync("HUI-01");
        var id = await SignedForAsync(tablet, tablet.Delivery(StoreTablet.Line(item, 6), StoreTablet.Line(other, 1)));

        (await PriceAsync(store, id)).Code.Should().Be("inventory.waiting_delivery_lines_invalid");
        (await PriceAsync(store, id, new { line = 0, unitPrice = 1 })).Code.Should().Be("inventory.waiting_delivery_lines_invalid");
        (await PriceAsync(store, id, new { line = 0, unitPrice = 1 }, new { line = 0, unitPrice = 1 })).Code.Should().Be("inventory.waiting_delivery_lines_invalid");
        (await PriceAsync(store, id, new { line = 0, unitPrice = 1 }, null!)).Code.Should().Be("inventory.waiting_delivery_lines_invalid");
        (await PriceAsync(store, id, new { line = 0, unitPrice = 1 }, new { line = 1 })).Code.Should().Be("inventory.receipt_price_invalid", "no price is not a price of nothing");
        (await OnlyAsync(store)).GetProperty("status").GetString().Should().Be("open");
        (await InStoreAsync(store, "stock")).Should().BeEmpty("the line that was right is not received alone");

        (await PriceAsync(store, id, new { line = 1, unitPrice = 9 }, new { line = 0, unitPrice = 2 })).Status.Should().Be(HttpStatusCode.OK, "in any order");
        ((await store.HeldAsync(item)).GetProperty("value").GetDecimal(), (await store.HeldAsync(other)).GetProperty("value").GetDecimal()).Should().Be((12m, 9m));
    }

    [Fact]
    public async Task A_serial_number_written_down_wrong_is_put_right_beside_what_was_signed()
    {
        var (store, tablet, item) = await StartAsync(Followed.BySerial);
        var id = await SignedForAsync(tablet, tablet.Delivery(StoreTablet.Line(item, 1, "SN-3")));

        (await PriceAsync(store, id, new { line = 0, unitPrice = 450 })).Status.Should().Be(HttpStatusCode.BadRequest, "the item is followed by serial number");
        var priced = await PriceAsync(store, id, new { line = 0, unitPrice = 450, serials = These("SN-8") });

        priced.Body.GetProperty("lines")[0].GetProperty("serials")[0].GetString().Should().Be("SN-3", "what was signed is never changed");
        (await InStoreAsync(store, "receipts")).Single().GetProperty("lines")[0].GetProperty("serials")[0].GetString().Should().Be("SN-8");
    }

    [Fact]
    public async Task Parts_given_from_a_delivery_before_it_is_priced_are_posted_after_it()
    {
        var (store, tablet, item) = await StartAsync();
        var delivery = await SignedForAsync(tablet, tablet.Delivery(StoreTablet.Line(item, 6)));
        var issue = tablet.Issue(StoreTablet.Line(item, 2));
        (await tablet.SendAsync(issue)).Should().BeOfType<HandlerOutcome.Conflict>().Which.Flags.Should().Contain("NOT_POSTED");

        (await PriceAsync(store, delivery, new { line = 0, unitPrice = 5 })).Status.Should().Be(HttpStatusCode.OK);
        var posted = await store.PostAsync(new($"warehouses/{store.Store}/unposted-issues/{issue["issueId"]!.GetValue<string>()}/post"), new { });

        posted.Status.Should().Be(HttpStatusCode.OK);
        (await store.HeldAsync(item)).GetProperty("quantity").GetDecimal().Should().Be(4);
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Goods_typed_in_the_portal_for_the_same_paper_are_shown_while_the_delivery_waits()
    {
        var (store, tablet, item) = await StartAsync();
        var record = tablet.Delivery(StoreTablet.Line(item, 6));
        record["reference"] = " bl-77";
        var id = await SignedForAsync(tablet, record);
        (await OnlyAsync(store)).GetProperty("samePaper").GetArrayLength().Should().Be(0);
        object[] lines = [new { itemId = item, quantity = 6, unitPrice = 3 }];
        var typed = await store.PostAsync(new($"warehouses/{store.Store}/receipts"), new { supplier = "comptoir du sud", reference = "BL-77", receivedOn = "2026-12-20", lines });
        (await store.PostAsync(new($"warehouses/{store.Store}/receipts"), new { supplier = "Comptoir du Sud", reference = "BL-78", receivedOn = "2026-12-20", lines })).Status.Should().Be(HttpStatusCode.Created);

        (await OnlyAsync(store)).GetProperty("samePaper").EnumerateArray().Select(one => one.GetString()).Should().Equal(typed.Body.GetProperty("number").GetString());
        (await CloseAsync(store, id, "Already typed in the portal")).Status.Should().Be(HttpStatusCode.OK);
        (await OnlyAsync(store)).GetProperty("samePaper").GetArrayLength().Should().Be(0, "nothing is left to decide");
    }

    [Fact]
    public async Task It_is_closed_with_a_reason_by_someone_who_did_not_sign_for_it()
    {
        var (store, tablet, item) = await StartAsync();
        var id = await SignedForAsync(tablet, tablet.Delivery(StoreTablet.Line(item, 6)));
        var signer = $"signer-{Guid.NewGuid():N}";
        host.Tablets.Link(signer, tablet.Issuer);

        store.Subject = InventoryHost.Storekeeper;
        (await CloseAsync(store, id, "Sent back")).Status.Should().Be(HttpStatusCode.Forbidden, "a storekeeper does not approve corrections");
        store.Subject = signer;
        (await CloseAsync(store, id, "Sent back")).Code.Should().Be("inventory.waiting_delivery_signer");
        store.Subject = null;
        (await CloseAsync(store, id, " ")).Code.Should().Be("inventory.waiting_delivery_reason_invalid");
        var closed = await CloseAsync(store, id, "Sent back the same day");

        (closed.Status, closed.Body.GetProperty("status").GetString(), closed.Body.GetProperty("closedFor").GetString()).Should().Be((HttpStatusCode.OK, "closed", "Sent back the same day"));
        (await PriceAsync(store, id, new { line = 0, unitPrice = 5 })).Code.Should().Be("inventory.waiting_delivery_not_open");
        (await CloseAsync(store, Guid.NewGuid(), "Sent back")).Code.Should().Be("inventory.waiting_delivery_not_found");
    }

    [Fact]
    public async Task A_delivery_with_something_off_is_kept_and_says_what()
    {
        var (store, _, item) = await StartAsync();
        var elsewhere = new StoreTablet(host, store, site: Guid.NewGuid());
        var turnedAway = new StoreTablet(host, store);
        host.Tablets.TurnAway(turnedAway.Issuer);

        FlagsOf(await elsewhere.DeliverAsync(elsewhere.Delivery(StoreTablet.Line(item, 1)))).Should().Equal("STORE_NOT_ON_SITE");
        FlagsOf(await turnedAway.DeliverAsync(turnedAway.Delivery(StoreTablet.Line(item, 1)))).Should().Equal("SIGNER_NOT_ALLOWED");

        (await InStoreAsync(store, "signed-deliveries")).Should().HaveCount(2).And.OnlyContain(one => one.GetProperty("flags").GetArrayLength() == 1);
    }

    [Fact]
    public async Task A_record_that_is_not_what_the_tablets_sign_is_refused_for_good()
    {
        var (store, tablet, item) = await StartAsync();
        var cases = new (string Why, Action<JsonObject> Change)[]
        {
            ("no lines", r => r["lines"] = new JsonArray()),
            ("a price", r => r["lines"]![0]!["unitPrice"] = 5),
            ("a quantity of nothing", r => r["lines"]![0]!["quantity"] = 0),
            ("no supplier", r => r["supplier"] = " "),
            ("no paper", r => r.Remove("reference")),
            ("a paper too long to keep", r => r["reference"] = new string('9', 61)),
            ("a note too long to keep", r => r["note"] = new string('n', 501)),
            ("an extra member", r => r["total"] = 5),
        };
        foreach (var (why, change) in cases)
        {
            var record = tablet.Delivery(StoreTablet.Line(item, 1));
            change(record);
            (await tablet.DeliverAsync(record)).Should().Be(new HandlerOutcome.Rejected("inventory.delivery_record_invalid", false), why);
        }

        var other = tablet.SinglePayloadOf(tablet.Delivery(StoreTablet.Line(item, 1)));
        other["envelope"]!["recordId"] = Guid.NewGuid().ToString();
        (await tablet.UploadAsync(other)).Should().Be(new HandlerOutcome.Rejected("inventory.envelope_mismatch", false));
        var unknown = tablet.Delivery(StoreTablet.Line(item, 1));
        unknown["warehouseId"] = (await StoreDriver.StartAsync(host)).Store.ToString();
        (await tablet.DeliverAsync(unknown)).Should().Be(new HandlerOutcome.Rejected("inventory.store_unknown", false), "another company's store is not known");
        (await InStoreAsync(store, "signed-deliveries")).Should().BeEmpty();
    }

    private static IReadOnlyList<string> FlagsOf(HandlerOutcome outcome) =>
        outcome.Should().BeOfType<HandlerOutcome.Conflict>().Which.Flags;
}
