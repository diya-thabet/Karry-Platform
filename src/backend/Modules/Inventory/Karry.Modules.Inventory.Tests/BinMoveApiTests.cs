using System.Net;
using System.Text.Json;

namespace Karry.Modules.Inventory.Tests;

/// <summary>Stock put in another bin of its store, or in one for the first time (C-50, ADR-0060 §14).</summary>
[Trait("Story", "US-P5-INV-01")]
public sealed class BinMoveApiTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private static readonly string[] Pieces = ["S-1", "S-2"];

    private static readonly string[] FirstPiece = ["S-1"];

    private static readonly string[] FirstPieceAsTyped = [" s-1 "];

    private static async Task<Guid> BinAsync(StoreDriver store, string code) =>
        (await store.PostAsync(new($"warehouses/{store.Store}/bins"), new { code })).Id;

    private static Task<Answer> MoveAsync(StoreDriver store, params object[] lines) => store.PostAsync(new($"warehouses/{store.Store}/bin-moves"), new { lines });

    private static async Task<string> PlacedAsync(StoreDriver store, Guid item) => string.Join("; ", (await store.HeldAsync(item)).GetProperty("placed").EnumerateArray()
        .Select(one => $"{one.GetProperty("bin").GetString()} {one.GetProperty("lot").GetString()} {one.GetProperty("quantity").GetDecimal():0.###}"));

    [Fact]
    public async Task Stock_goes_to_another_bin_and_neither_quantity_nor_value_changes()
    {
        var store = await StoreDriver.StartAsync(host);
        var (first, second) = (await BinAsync(store, "A-01"), await BinAsync(store, "B-02"));
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 5, unitPrice = 3, binId = first });

        var moved = await MoveAsync(store, new { itemId = item, quantity = 2, fromBinId = first, toBinId = second });

        moved.Status.Should().Be(HttpStatusCode.Created);
        (await PlacedAsync(store, item)).Should().Be("A-01  3; B-02  2");
        var held = await store.HeldAsync(item);
        (held.GetProperty("quantity").GetDecimal(), held.GetProperty("value").GetDecimal()).Should().Be((5m, 15m));
        var listed = (await store.GetAsync(new($"warehouses/{store.Store}/bin-moves"))).Body.GetProperty("items").EnumerateArray().Should().ContainSingle().Which.GetProperty("lines")[0];
        (listed.GetProperty("itemCode").GetString(), listed.GetProperty("fromBin").GetString(), listed.GetProperty("toBin").GetString()).Should().Be(("FILTRE", "A-01", "B-02"));
        (await store.IssueAsync(new { itemId = item, quantity = 2, binId = second })).Status.Should().Be(HttpStatusCode.Created);
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Stock_from_before_the_store_had_bins_is_placed_and_can_then_be_issued()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 5, unitPrice = 3 });
        var bin = await BinAsync(store, "A-01");
        (await store.IssueAsync(new { itemId = item, quantity = 1, binId = bin })).Code.Should().Be("inventory.stock_short_in_bin");

        (await MoveAsync(store, new { itemId = item, quantity = 6, toBinId = bin })).Code.Should().Be("inventory.stock_short_unplaced");
        (await MoveAsync(store, new { itemId = item, quantity = 3, toBinId = bin }, new { itemId = item, quantity = 3, toBinId = bin })).Code.Should().Be("inventory.stock_short_unplaced", "the first line took some");
        (await PlacedAsync(store, item)).Should().BeEmpty("a refused move keeps none of its lines");
        (await MoveAsync(store, new { itemId = item, quantity = 4, toBinId = bin })).Status.Should().Be(HttpStatusCode.Created);

        (await MoveAsync(store, new { itemId = item, quantity = 2, toBinId = bin })).Code.Should().Be("inventory.stock_short_unplaced", "one is left");
        (await store.IssueAsync(new { itemId = item, quantity = 4, binId = bin })).Status.Should().Be(HttpStatusCode.Created);
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_lot_is_placed_and_moved_apart_from_the_other_lots()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("GRAISSE", Followed.ByLot);
        await store.ReceiveAsync(new { itemId = item, quantity = 5, unitPrice = 2, lot = "L-1" }, new { itemId = item, quantity = 1, unitPrice = 2, lot = "L-2" });
        var (first, second) = (await BinAsync(store, "A-01"), await BinAsync(store, "B-02"));

        (await MoveAsync(store, new { itemId = item, quantity = 2, toBinId = first })).Code.Should().Be("inventory.issue_batch_invalid", "the lot is not named");
        (await MoveAsync(store, new { itemId = item, quantity = 2, toBinId = first, lot = "L-2" })).Code.Should().Be("inventory.stock_short_unplaced", "the other lot has more, this one has not");
        (await MoveAsync(store, new { itemId = item, quantity = 5, toBinId = first, lot = "l-1" }, new { itemId = item, quantity = 2, fromBinId = first, toBinId = second, lot = "L-1" }))
            .Status.Should().Be(HttpStatusCode.Created, "a line may move what an earlier one placed");

        (await PlacedAsync(store, item)).Should().Be("A-01 L-1 3; B-02 L-1 2");
        (await MoveAsync(store, new { itemId = item, quantity = 1, fromBinId = first, toBinId = second, lot = "L-2" })).Code.Should().Be("inventory.stock_short_in_bin");
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Pieces_are_named_and_leave_the_bin_they_are_in()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("INJ", Followed.BySerial);
        await store.ReceiveAsync(new { itemId = item, quantity = 2, unitPrice = 450, serials = Pieces });
        var (first, second) = (await BinAsync(store, "A-01"), await BinAsync(store, "B-02"));

        (await MoveAsync(store, new { itemId = item, quantity = 2, toBinId = first, serials = Pieces })).Status.Should().Be(HttpStatusCode.Created);
        (await MoveAsync(store, new { itemId = item, quantity = 1, fromBinId = second, toBinId = first, serials = FirstPiece })).Code.Should().Be("inventory.stock_short_in_bin");
        (await MoveAsync(store, new { itemId = item, quantity = 1, fromBinId = first, toBinId = second, serials = FirstPieceAsTyped })).Status.Should().Be(HttpStatusCode.Created);
        (await MoveAsync(store, new { itemId = item, quantity = 1, fromBinId = first, toBinId = second, serials = FirstPiece })).Code.Should().Be("inventory.issue_serial_missing", "it is in the other bin now");

        (await store.IssueAsync(new { itemId = item, quantity = 1, binId = first, serials = FirstPiece })).Code.Should().Be("inventory.issue_serial_missing");
        (await store.IssueAsync(new { itemId = item, quantity = 1, binId = second, serials = FirstPiece })).Status.Should().Be(HttpStatusCode.Created);
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Two_moves_of_the_last_one_at_once_let_one_through()
    {
        var store = await StoreDriver.StartAsync(host);
        var (first, second) = (await BinAsync(store, "A-01"), await BinAsync(store, "B-02"));
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 1, unitPrice = 3, binId = first });
        var line = new { itemId = item, quantity = 1, fromBinId = first, toBinId = second };

        var answers = await Task.WhenAll(MoveAsync(store, line), MoveAsync(store, line));

        answers.Select(answer => answer.Status).Order().Should().Equal(HttpStatusCode.Created, HttpStatusCode.Conflict);
        (await PlacedAsync(store, item)).Should().Be("B-02  1");
        (await store.DifferencesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_move_needs_lines_quantities_and_another_bin_of_the_store()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 5, unitPrice = 3 });
        (await MoveAsync(store, new { itemId = item, quantity = 1, toBinId = Guid.NewGuid() })).Code.Should().Be("inventory.bin_unknown", "the store has no bins");
        var bin = await BinAsync(store, "A-01");

        (await MoveAsync(store)).Code.Should().Be("inventory.bin_move_lines_invalid");
        (await MoveAsync(store, new { itemId = item, quantity = 1, fromBinId = bin, toBinId = bin })).Code.Should().Be("inventory.bin_move_lines_invalid");
        (await MoveAsync(store, new { itemId = item, quantity = 1, fromBinId = bin })).Code.Should().Be("inventory.bin_required");
        (await MoveAsync(store, new { itemId = item, quantity = 1, fromBinId = Guid.NewGuid(), toBinId = bin })).Code.Should().Be("inventory.bin_unknown");
        (await MoveAsync(store, new { itemId = item, quantity = 0, toBinId = bin })).Code.Should().Be("inventory.receipt_quantity_invalid");
        (await MoveAsync(store, new { itemId = Guid.NewGuid(), quantity = 1, toBinId = bin })).Code.Should().Be("inventory.receipt_item_unusable");
    }

    [Fact]
    public async Task Another_company_finds_no_store_and_finance_reads_the_moves_but_makes_none()
    {
        var store = await StoreDriver.StartAsync(host);
        var other = await StoreDriver.StartAsync(host);
        var bin = await BinAsync(store, "A-01");
        var line = new { itemId = Guid.NewGuid(), quantity = 1, toBinId = bin };

        (await other.PostAsync(new($"warehouses/{store.Store}/bin-moves"), new { lines = new[] { line } })).Status.Should().Be(HttpStatusCode.NotFound);
        (await other.GetAsync(new($"warehouses/{store.Store}/bin-moves"))).Status.Should().Be(HttpStatusCode.NotFound);
        store.Subject = InventoryHost.Finance;
        (await store.GetAsync(new($"warehouses/{store.Store}/bin-moves"))).Body.GetProperty("items").ValueKind.Should().Be(JsonValueKind.Array);
        (await MoveAsync(store, line)).Status.Should().Be(HttpStatusCode.Forbidden);
    }
}
