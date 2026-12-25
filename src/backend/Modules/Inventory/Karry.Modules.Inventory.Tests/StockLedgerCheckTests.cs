using System.Net;
using Karry.BuildingBlocks.Outbox;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Infrastructure;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Inventory.Tests;

/// <summary>ADR-0057 §14: the nightly check finds stock that does not match its ledger, and nothing else.</summary>
[Trait("Story", "US-P5-INV-08")]
public sealed class StockLedgerCheckTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private static readonly string[] Pieces = ["SN-1", "SN-2"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A change made behind the application's back, and the kind of difference it must be found as.</summary>
    public sealed record Damage(string Sql, string Kind);

    /// <summary>A return posted behind the application's back, and the difference it must be found as.</summary>
    public sealed record ExtraReturn(string Quantity, string Kind, int Expected, int Actual);

    [Fact]
    public async Task Stock_that_follows_its_ledger_has_no_difference()
    {
        var company = await StockedCompanyAsync();

        (await FoundAsync(company)).Should().BeEmpty();
    }

    public static TheoryData<Damage> StockDamages => new()
    {
        new Damage("UPDATE inventory.stock_balances SET quantity = quantity + 1", "quantity"),
        new Damage("UPDATE inventory.stock_balances SET value = value + 1", "value"),
        new Damage("UPDATE inventory.stock_lots SET quantity = quantity + 1", "lot"),
        new Damage("DELETE FROM inventory.stock_serials WHERE serial = 'SN-1'", "serials"),
        new Damage("UPDATE inventory.stock_placements SET quantity = quantity + 1", "placed"),
        new Damage("UPDATE inventory.stock_placements SET quantity = quantity + 1 WHERE lot = 'L-1'", "placed-lot"),
        new Damage("UPDATE inventory.stock_balances SET quantity = 0", "empty-value"),
    };

    [Theory]
    [MemberData(nameof(StockDamages))]
    public async Task A_difference_between_the_stock_and_its_ledger_is_found_in_that_company_only(Damage damage)
    {
        var damaged = await StockedCompanyAsync();
        var untouched = await StockedCompanyAsync();
        await ExecuteAsync(damaged, damage.Sql);

        var found = await FoundAsync(damaged);

        found.Select(difference => difference.Kind).Should().Contain(damage.Kind);
        (await FoundAsync(untouched)).Should().BeEmpty();
    }

    public static TheoryData<ExtraReturn> ExtraReturns => new()
    {
        new ExtraReturn("1", "returned", 1, 2),
        new ExtraReturn("0.5", "returned-value", 4, 5),
    };

    [Theory]
    [MemberData(nameof(ExtraReturns))]
    public async Task More_come_back_than_left_is_found(ExtraReturn extra)
    {
        var (store, issue) = await IssuedAsync();
        await store.ReturnAsync(issue, new { line = 0, quantity = 1 });
        (await store.DifferencesAsync()).Should().BeEmpty();

        // Posted behind the application's back: one more of the line, or a part of one worth more than was left.
        await ExecuteAsync(store, $$"""
            INSERT INTO inventory.stock_returns (id, tenant_id, warehouse_id, issue_id, currency, lines, returned_at)
            SELECT gen_random_uuid(), tenant_id, warehouse_id, id, currency, '[{"Line":0,"Quantity":{{extra.Quantity}},"Value":1}]', now() FROM inventory.stock_issues
            """);

        var found = (await store.DifferencesAsync()).Single(difference => difference.Kind == extra.Kind);
        (found.SubjectId, found.Expected, found.Actual).Should().Be((issue, extra.Expected, extra.Actual));
    }

    [Fact]
    public async Task A_cost_maintenance_was_never_told_of_is_found_once_it_had_time_to_arrive()
    {
        var (store, issue) = await IssuedAsync();
        var back = (await store.ReturnAsync(issue, new { line = 0, quantity = 1 })).Id;

        (await CostsAsync(store, TimeSpan.Zero)).Should().BeEmpty("it may still be on its way");
        (await CostsAsync(store, TimeSpan.FromHours(2))).Select(found => (found.Kind, found.SubjectId, found.Expected, found.Actual))
            .Should().BeEquivalentTo([("cost", issue, 4m, 0m), ("cost", back, -4m, 0m)]);

        await host.Services.GetRequiredService<OutboxDispatcher<InventoryDbContext>>().DispatchPendingAsync(1000, Ct);

        (await CostsAsync(store, TimeSpan.FromHours(2))).Should().BeEmpty();
    }

    public static TheoryData<Damage> RoadDamages => new()
    {
        new Damage("INSERT INTO inventory.transit_entries SELECT gen_random_uuid(), tenant_id, transfer_id, line, item_id, 1, unit, 0, currency, lot, serial, now() FROM inventory.transit_entries", "transfer"),
        new Damage("INSERT INTO inventory.transit_entries SELECT gen_random_uuid(), tenant_id, transfer_id, line, item_id, 0, unit, 1, currency, lot, serial, now() FROM inventory.transit_entries", "transfer-value"),
        new Damage("UPDATE inventory.stock_transfers SET status = 4", "on-road"),
    };

    [Theory]
    [MemberData(nameof(RoadDamages))]
    public async Task Goods_on_the_road_that_do_not_match_what_left_are_found(Damage damage)
    {
        var road = await TransferDriver.StartAsync(host);
        var item = await road.Sender.ItemAsync("FILTRE");
        await road.Sender.ReceiveAsync(new { itemId = item, quantity = 3, unitPrice = 4 });
        var transfer = await road.SendAsync(new { itemId = item, quantity = 2 });
        (await road.Sender.DifferencesAsync()).Should().BeEmpty();

        await ExecuteAsync(road.Sender, damage.Sql);

        (await road.Sender.DifferencesAsync()).Should().Contain(difference => difference.Kind == damage.Kind && difference.SubjectId == transfer);
    }

    [Theory]
    [InlineData("UPDATE inventory.stock_transfers SET settlements = '[]'")]
    [InlineData("UPDATE inventory.stock_transfers SET settlements = jsonb_set(settlements, '{0,Quantity}', '2')")]
    public async Task A_write_off_that_does_not_match_what_left_the_road_is_found(string damage)
    {
        var road = await TransferDriver.StartAsync(host);
        var item = await road.Sender.ItemAsync("FILTRE");
        await road.Sender.ReceiveAsync(new { itemId = item, quantity = 3, unitPrice = 4 });
        var transfer = await road.SendAsync(new { itemId = item, quantity = 2 });
        await road.ReceiveAsync(transfer, new { line = 0, missing = 1 });
        (await road.SettleAsync(transfer, road.OtherSite, new { line = 0, outcome = "written-off", quantity = 1, reason = "Perdu" })).Status.Should().Be(HttpStatusCode.OK);
        (await road.Sender.DifferencesAsync()).Should().BeEmpty();

        await ExecuteAsync(road.Sender, damage);

        (await road.Sender.DifferencesAsync()).Should().Contain(difference => difference.Kind == "transfer" && difference.SubjectId == transfer);
    }

    /// <summary>A company where one part worth 4 was issued to a work order.</summary>
    private async Task<(StoreDriver Store, Guid Issue)> IssuedAsync()
    {
        var store = await StoreDriver.StartAsync(host);
        var item = await store.ItemAsync("FILTRE");
        await store.ReceiveAsync(new { itemId = item, quantity = 3, unitPrice = 4 });
        return (store, (await store.IssueAsync(new { itemId = item, quantity = 1 })).Id);
    }

    /// <summary>What the check of the costs finds when it runs so long from now.</summary>
    private async Task<IReadOnlyList<StockDifference>> CostsAsync(StoreDriver store, TimeSpan later)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(store.Company));
        return await scope.ServiceProvider.GetRequiredService<IssuedCostCheck>().DifferencesAsync(DateTimeOffset.UtcNow + later, Ct);
    }

    private async Task<IReadOnlyList<StockDifference>> FoundAsync(StoreDriver store)
    {
        var run = await host.Services.GetRequiredService<StockLedgerCheck>().RunAsync(Ct);
        run.Failed.Should().Be(0);
        return run.Found.GetValueOrDefault(store.Company) ?? [];
    }

    private async Task ExecuteAsync(StoreDriver store, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{store.Company}', true)", connection, transaction))
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }

        await using var damage = new NpgsqlCommand(sql, connection, transaction);
        (await damage.ExecuteNonQueryAsync(Ct)).Should().BeGreaterThan(0);
        await transaction.CommitAsync(Ct);
    }

    /// <summary>A company with a store that has a bin, and one item of each kind of tracking received into it.</summary>
    private async Task<StoreDriver> StockedCompanyAsync()
    {
        var store = await StoreDriver.StartAsync(host);
        var bin = (await store.PostAsync(new($"warehouses/{store.Store}/bins"), new { code = "A-01" })).Id;
        var plain = (await store.PostAsync(new("items"), new { code = "HUILE", name = "Huile", category = "lubricant", unit = "l", tracking = "none" })).Id;
        var lot = (await store.PostAsync(new("items"), new { code = "GRAISSE", name = "Graisse", category = "lubricant", unit = "kg", tracking = "lot" })).Id;
        var serial = (await store.PostAsync(new("items"), new { code = "INJ", name = "Injecteur", category = "spare-part", unit = "pcs", tracking = "serial" })).Id;
        await store.ReceiveAsync(
            new { itemId = plain, quantity = 4, unitPrice = 2, binId = bin },
            new { itemId = lot, quantity = 3, unitPrice = 5, lot = "L-1", binId = bin },
            new { itemId = serial, quantity = 2, unitPrice = 450, serials = Pieces, binId = bin });
        return store;
    }
}
