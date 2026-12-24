using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Sync;

namespace Karry.Modules.Inventory.Tests;

/// <summary>
/// Parts handed over with two signatures on the store tablet (US-P5-INV-05 AC1, AC4; ADR-0059): kept whatever is off,
/// posted by the same rules as in the portal, and left for a person when the stock cannot say where they came from.
/// </summary>
[Trait("Story", "US-P5-INV-05")]
public sealed class SignedIssueTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private static string[] These(params string[] serials) => serials;

    private static Guid IdOf(JsonObject record) => Guid.Parse(record["issueId"]!.GetValue<string>());

    private static async Task<decimal> HeldAsync(StoreDriver store, Guid item) => (await store.HeldAsync(item)).GetProperty("quantity").GetDecimal();

    private static async Task<IReadOnlyList<JsonElement>> UnpostedAsync(StoreDriver store) =>
        [.. (await store.GetAsync(new($"warehouses/{store.Store}/unposted-issues"))).Body.GetProperty("items").EnumerateArray()];

    private static async Task<IReadOnlyList<JsonElement>> IssuesAsync(StoreDriver store) =>
        [.. (await store.GetAsync(new($"warehouses/{store.Store}/issues"))).Body.GetProperty("items").EnumerateArray()];

    private static Task<Answer> SettleAsync(StoreDriver store, (Guid Issue, string How) what, object body) =>
        store.PostAsync(new($"warehouses/{store.Store}/unposted-issues/{what.Issue}/{what.How}"), body);

    private async Task<(StoreDriver Store, StoreTablet Tablet, Guid Item)> WithStockAsync(int held)
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FIL-01");
        await store.ReceiveAsync(new { itemId = item, quantity = held, unitPrice = 4 });
        return (store, new StoreTablet(host, store), item);
    }

    private static HandlerOutcome NotPosted(Guid id, HandlerOutcome outcome)
    {
        outcome.Should().BeOfType<HandlerOutcome.Conflict>().Which.Flags.Should().Contain("NOT_POSTED");
        ((HandlerOutcome.Conflict)outcome).RecordId.Should().Be(id);
        return outcome;
    }

    [Fact]
    public async Task An_issue_signed_by_two_people_leaves_the_stock_once_however_often_it_is_sent()
    {
        var (store, tablet, item) = await WithStockAsync(5);
        var record = tablet.Issue(StoreTablet.Line(item, 2));
        var payload = tablet.PayloadOf(record);

        (await tablet.UploadAsync(payload)).Should().Be(new HandlerOutcome.Accepted(IdOf(record)));
        (await tablet.UploadAsync(payload)).Should().Be(new HandlerOutcome.Accepted(IdOf(record)));
        (await tablet.SendAsync(record)).Should().Be(new HandlerOutcome.Rejected("inventory.issue_record_exists", false), "the same ID signed again is another record");

        (await HeldAsync(store, item)).Should().Be(3);
        var issue = (await IssuesAsync(store)).Should().ContainSingle().Which;
        (issue.GetProperty("signedIssueId").GetGuid(), issue.GetProperty("total").GetDecimal(), issue.GetProperty("issuedBy").GetString())
            .Should().Be((IdOf(record), 8m, tablet.Issuer.ToString()));
        (await UnpostedAsync(store)).Should().BeEmpty();
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task An_issue_one_line_of_which_is_short_takes_nothing_and_waits_for_a_person()
    {
        var (store, tablet, item) = await WithStockAsync(5);
        var scarce = await store.ItemAsync("INJ-01");
        await store.ReceiveAsync(new { itemId = scarce, quantity = 1, unitPrice = 450 });
        var record = tablet.Issue(StoreTablet.Line(item, 2), StoreTablet.Line(scarce, 3));

        var payload = tablet.PayloadOf(record);

        NotPosted(IdOf(record), await tablet.UploadAsync(payload));
        NotPosted(IdOf(record), await tablet.UploadAsync(payload));

        (await HeldAsync(store, item)).Should().Be(5, "the line that could be taken is not taken alone");
        (await HeldAsync(store, scarce)).Should().Be(1);
        (await IssuesAsync(store)).Should().BeEmpty();
        var waiting = (await UnpostedAsync(store)).Should().ContainSingle().Which;
        (waiting.GetProperty("status").GetString(), waiting.GetProperty("code").GetString()).Should().Be(("open", "inventory.stock_short"));
        (waiting.GetProperty("issuer").GetProperty("name").GetString(), waiting.GetProperty("receiver").GetProperty("name").GetString()).Should().Be(("Sami Magasinier", "Mourad Mécano"));
        waiting.GetProperty("lines").GetArrayLength().Should().Be(2);
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task The_last_piece_given_from_two_tablets_is_posted_once_and_the_other_waits()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("INJ-01", Followed.BySerial);
        await store.ReceiveAsync(new { itemId = item, quantity = 1, unitPrice = 450, serials = These("SN-1") });
        var (one, other) = (new StoreTablet(host, store), new StoreTablet(host, store));

        var outcomes = await Task.WhenAll(one.SendAsync(one.Issue(StoreTablet.Line(item, 1, "SN-1"))), other.SendAsync(other.Issue(StoreTablet.Line(item, 1, "sn-1"))));

        outcomes.OfType<HandlerOutcome.Accepted>().Should().ContainSingle();
        outcomes.OfType<HandlerOutcome.Conflict>().Should().ContainSingle();
        (await IssuesAsync(store)).Should().ContainSingle();
        (await UnpostedAsync(store)).Should().ContainSingle();
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task What_waits_is_posted_once_when_the_stock_is_right()
    {
        var (store, tablet, item) = await WithStockAsync(1);
        var record = tablet.Issue(StoreTablet.Line(item, 3));
        var id = IdOf(record);
        NotPosted(id, await tablet.SendAsync(record));

        (await SettleAsync(store, (id, "post"), new { })).Code.Should().Be("inventory.stock_short", "nothing changed");
        (await UnpostedAsync(store)).Single().GetProperty("status").GetString().Should().Be("open");
        await store.ReceiveAsync(new { itemId = item, quantity = 4, unitPrice = 4 });
        var posted = await SettleAsync(store, (id, "post"), new { });

        (posted.Status, posted.Body.GetProperty("status").GetString()).Should().Be((HttpStatusCode.OK, "posted"));
        (await SettleAsync(store, (id, "post"), new { })).Code.Should().Be("inventory.unposted_issue_not_open");
        (await HeldAsync(store, item)).Should().Be(2);
        var issue = (await IssuesAsync(store)).Should().ContainSingle().Which;
        (issue.GetProperty("signedIssueId").GetGuid(), issue.GetProperty("issuedBy").GetString()).Should().Be((id, tablet.Issuer.ToString()), "who handed the parts over signed; who settled it is on what waited");
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_piece_written_down_wrong_is_corrected_beside_what_was_signed()
    {
        var store = await StoreDriver.StartAsync(host);
        var tablet = new StoreTablet(host, store);
        var item = await store.ItemAsync("INJ-01", Followed.BySerial);
        await store.ReceiveAsync(new { itemId = item, quantity = 1, unitPrice = 450, serials = These("SN-8") });
        var record = tablet.Issue(StoreTablet.Line(item, 1, "SN-3"));
        NotPosted(IdOf(record), await tablet.SendAsync(record));

        (await SettleAsync(store, (IdOf(record), "post"), new { corrections = new[] { new { line = 1, serials = These("SN-8") } } })).Code.Should().Be("inventory.unposted_issue_correction_invalid");
        var posted = await SettleAsync(store, (IdOf(record), "post"), new { corrections = new[] { new { line = 0, serials = These("SN-8") } } });

        posted.Status.Should().Be(HttpStatusCode.OK);
        posted.Body.GetProperty("lines")[0].GetProperty("serials")[0].GetString().Should().Be("SN-3", "what was signed is never changed");
        posted.Body.GetProperty("corrections")[0].GetProperty("serials")[0].GetString().Should().Be("SN-8");
        (await IssuesAsync(store)).Single().GetProperty("lines")[0].GetProperty("serials")[0].GetString().Should().Be("SN-8");
    }

    [Fact]
    public async Task What_waits_is_closed_with_a_reason_by_someone_who_did_not_sign_it()
    {
        var (store, tablet, item) = await WithStockAsync(1);
        var record = tablet.Issue(StoreTablet.Line(item, 3));
        var close = (IdOf(record), "close");
        NotPosted(IdOf(record), await tablet.SendAsync(record));
        var signer = $"signer-{Guid.NewGuid():N}";
        host.Tablets.Link(signer, tablet.Receiver);

        store.Subject = InventoryHost.Storekeeper;
        (await SettleAsync(store, close, new { reason = "Counted again" })).Status.Should().Be(HttpStatusCode.Forbidden, "a storekeeper does not approve corrections");
        store.Subject = signer;
        (await SettleAsync(store, close, new { reason = "Counted again" })).Code.Should().Be("inventory.unposted_issue_signer");
        store.Subject = null;
        (await SettleAsync(store, close, new { reason = " " })).Code.Should().Be("inventory.unposted_issue_reason_invalid");
        var closed = await SettleAsync(store, close, new { reason = "The parts were brought back the same day" });

        (closed.Status, closed.Body.GetProperty("status").GetString()).Should().Be((HttpStatusCode.OK, "closed"));
        (await SettleAsync(store, (IdOf(record), "post"), new { })).Code.Should().Be("inventory.unposted_issue_not_open");
        (await HeldAsync(store, item)).Should().Be(1);
    }

    [Theory]
    [InlineData("archived", "inventory.warehouse_archived")]
    [InlineData("quarantine", "inventory.store_is_quarantine")]
    [InlineData("work order", "inventory.issue_work_order_unusable")]
    [InlineData("machine", "inventory.issue_asset_unusable")]
    public async Task An_issue_that_can_never_be_posted_as_it_is_waits_and_can_be_closed(string what, string code)
    {
        var (store, tablet, item) = await WithStockAsync(5);
        var record = tablet.Issue(StoreTablet.Line(item, 1));
        var where = store.Store;
        switch (what)
        {
            case "archived":
                where = (await store.PostAsync(new("warehouses"), new { siteId = host.Sites.Add(), name = "Ancien", kind = "site" })).Id;
                (await store.PostAsync(new($"warehouses/{where}/archive"), new { })).Status.Should().Be(HttpStatusCode.OK);
                break;
            case "quarantine":
                where = (await store.PostAsync(new("warehouses"), new { siteId = store.Site, name = "Quarantaine", kind = "quarantine" })).Id;
                break;
            case "work order":
                record["workOrderId"] = Guid.NewGuid().ToString();
                break;
            default:
                record.Remove("workOrderId");
                (record["assetId"], record["reason"]) = (Guid.NewGuid().ToString(), "Repair");
                break;
        }

        record["warehouseId"] = where.ToString();
        NotPosted(IdOf(record), await tablet.SendAsync(record));

        var waiting = (await store.GetAsync(new($"warehouses/{where}/unposted-issues"))).Body.GetProperty("items")[0];
        waiting.GetProperty("code").GetString().Should().Be(code);
        (await store.PostAsync(new($"warehouses/{where}/unposted-issues/{IdOf(record)}/close"), new { reason = "Entered by hand elsewhere" })).Status.Should().Be(HttpStatusCode.OK);
        (await HeldAsync(store, item)).Should().Be(5);
    }

    [Fact]
    public async Task A_time_written_with_an_offset_is_kept_as_the_same_moment()
    {
        var (store, tablet, item) = await WithStockAsync(1);
        var record = tablet.Issue(StoreTablet.Line(item, 2));
        record["at"] = "2026-12-24T10:00:00.000+01:00";

        NotPosted(IdOf(record), await tablet.SendAsync(record));

        (await UnpostedAsync(store)).Single().GetProperty("signedAt").GetDateTimeOffset().Should().Be(new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task An_issue_with_something_off_is_posted_and_says_what()
    {
        var (store, tablet, item) = await WithStockAsync(9);
        var closed = tablet.Issue(StoreTablet.Line(item, 1));
        closed["workOrderId"] = host.Targets.AddWorkOrder(host.Targets.AddMachine(), open: false).ToString();
        var gone = tablet.Issue(StoreTablet.Line(item, 1));
        gone.Remove("workOrderId");
        (gone["assetId"], gone["reason"]) = (host.Targets.AddMachine(disposed: true).ToString(), "Last repair");
        var elsewhere = new StoreTablet(host, store, site: Guid.NewGuid());
        var turnedAway = new StoreTablet(host, store);
        host.Tablets.TurnAway(turnedAway.Issuer);
        host.Tablets.TurnAway(turnedAway.Receiver);
        var alone = new StoreTablet(host, store);
        alone.Receiver = alone.Issuer;

        FlagsOf(await tablet.SendAsync(closed)).Should().Equal("WORK_ORDER_CLOSED");
        FlagsOf(await tablet.SendAsync(gone)).Should().Equal("MACHINE_OUT_OF_SERVICE");
        FlagsOf(await elsewhere.SendAsync(elsewhere.Issue(StoreTablet.Line(item, 1)))).Should().Equal("STORE_NOT_ON_SITE");
        FlagsOf(await turnedAway.SendAsync(turnedAway.Issue(StoreTablet.Line(item, 1)))).Should().Equal("SIGNER_NOT_ALLOWED", "RECEIVER_NOT_ALLOWED");
        FlagsOf(await alone.SendAsync(alone.Issue(StoreTablet.Line(item, 1)))).Should().Equal("RECEIVER_IS_ISSUER");

        (await HeldAsync(store, item)).Should().Be(4);
        (await UnpostedAsync(store)).Should().BeEmpty();
    }

    [Fact]
    public async Task An_issue_by_someone_who_does_not_keep_the_store_is_posted_and_says_so()
    {
        var (store, keeper, item) = await WithStockAsync(9);
        var other = new StoreTablet(host, store);
        FlagsOf(await other.SendAsync(other.Issue(StoreTablet.Line(item, 1)))).Should().BeEmpty("the store has named nobody");
        await KeepsAsync(store, new { userId = keeper.Issuer, from = "2026-03-01", to = "2026-03-31" });

        FlagsOf(await keeper.SendAsync(On("2026-03-31T22:59:00.000Z", keeper.Issue(StoreTablet.Line(item, 1))))).Should().BeEmpty("the duty ended since, and covered that day");
        FlagsOf(await other.SendAsync(On("2026-03-31T22:59:00.000Z", other.Issue(StoreTablet.Line(item, 1))))).Should().Equal("SIGNER_NOT_KEEPER");
        FlagsOf(await other.SendAsync(On("2026-03-31T23:01:00.000Z", other.Issue(StoreTablet.Line(item, 1))))).Should().BeEmpty("it is April on the site, and nobody keeps the store");

        (await HeldAsync(store, item)).Should().Be(5, "all four are posted");
        (await UnpostedAsync(store)).Should().BeEmpty();
    }

    private static JsonObject On(string at, JsonObject record)
    {
        record["at"] = at;
        return record;
    }

    private static async Task KeepsAsync(StoreDriver store, object duty) =>
        (await store.PostAsync(new($"warehouses/{store.Store}/keepers"), duty)).Status.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Created);

    [Fact]
    public async Task A_command_refused_in_an_upload_leaves_nothing_behind_for_the_next()
    {
        var (store, tablet, item) = await WithStockAsync(5);
        var forged = tablet.PayloadOf(tablet.Issue(StoreTablet.Line(item, 1)));
        forged["coSignature"]!["deviceSignature"] = forged["deviceSignature"]!.DeepClone();
        var tooMuch = tablet.Issue(StoreTablet.Line(item, 50));
        var fine = tablet.Issue(StoreTablet.Line(item, 2));

        var outcomes = await tablet.BatchAsync(forged, tablet.PayloadOf(tooMuch), tablet.PayloadOf(fine));

        outcomes[0].Should().BeOfType<HandlerOutcome.Rejected>().Which.Code.Should().Be("trust.envelope_signature_invalid");
        NotPosted(IdOf(tooMuch), outcomes[1]);
        outcomes[2].Should().Be(new HandlerOutcome.Accepted(IdOf(fine)));
        (await HeldAsync(store, item)).Should().Be(3);
        (await UnpostedAsync(store)).Should().ContainSingle();
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_record_that_is_not_what_the_tablets_sign_is_refused_for_good()
    {
        var (store, tablet, item) = await WithStockAsync(5);
        var cases = new (string Why, Action<JsonObject> Change)[]
        {
            ("no lines", r => r["lines"] = new JsonArray()),
            ("a quantity of nothing", r => r["lines"]![0]!["quantity"] = 0),
            ("a quantity no store holds", r => r["lines"]![0]!["quantity"] = 79_000_000_000_000_000_000_000_000_000m),
            ("a quantity of four decimals", r => r["lines"]![0]!["quantity"] = 1.0001m),
            ("a line without its item", r => r["lines"]![0]!.AsObject().Remove("itemId")),
            ("an extra member in a line", r => r["lines"]![0]!["price"] = 1),
            ("an extra member", r => r["receiver"] = "me"),
            ("nowhere to go", r => r.Remove("workOrderId")),
            ("two places to go", r => r["assetId"] = Guid.NewGuid().ToString()),
            ("a machine without a reason", r => { r.Remove("workOrderId"); r["assetId"] = Guid.NewGuid().ToString(); }),
        };
        foreach (var (why, change) in cases)
        {
            var record = tablet.Issue(StoreTablet.Line(item, 1));
            change(record);
            (await tablet.SendAsync(record)).Should().Be(new HandlerOutcome.Rejected("inventory.issue_record_invalid", false), why);
        }

        var single = tablet.PayloadOf(tablet.Issue(StoreTablet.Line(item, 1)));
        single.Remove("coSignature");
        (await tablet.UploadAsync(single)).Should().Be(new HandlerOutcome.Rejected("inventory.issue_record_invalid", false), "one signature is not a hand-over");
        var other = tablet.PayloadOf(tablet.Issue(StoreTablet.Line(item, 1)));
        other["coSignature"]!["envelope"]!["recordId"] = Guid.NewGuid().ToString();
        (await tablet.UploadAsync(other)).Should().Be(new HandlerOutcome.Rejected("inventory.envelope_mismatch", false));
        var unknown = tablet.Issue(StoreTablet.Line(item, 1));
        unknown["warehouseId"] = (await StoreDriver.StartAsync(host)).Store.ToString();
        (await tablet.SendAsync(unknown)).Should().Be(new HandlerOutcome.Rejected("inventory.store_unknown", false), "another company's store is not known");

        (await HeldAsync(store, item)).Should().Be(5);
    }

    /// <summary>What the answer says is off; nothing when it is simply accepted.</summary>
    private static IReadOnlyList<string> FlagsOf(HandlerOutcome outcome) =>
        outcome is HandlerOutcome.Accepted ? [] : outcome.Should().BeOfType<HandlerOutcome.Conflict>().Which.Flags;
}
