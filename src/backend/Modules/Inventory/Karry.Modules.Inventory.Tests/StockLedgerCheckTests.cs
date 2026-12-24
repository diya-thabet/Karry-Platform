using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Outbox;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Inventory.Application;
using Karry.Modules.Inventory.Infrastructure;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Inventory.Tests;

/// <summary>ADR-0057 §14: the nightly check finds stock that does not match its ledger, and nothing else.</summary>
[Trait("Story", "US-P5-INV-08")]
public sealed class StockLedgerCheckTests(InventoryHost host) : IClassFixture<InventoryHost>
{
    private const string Api = "/api/v1/inventory";

    private static readonly string[] Pieces = ["SN-1", "SN-2"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Caller(string Token);

    private sealed record Company(Guid Id)
    {
        public Caller Admin => new(TestTokens.ForTenant(Id));
    }

    [Fact]
    public async Task Stock_that_follows_its_ledger_has_no_difference()
    {
        var company = await StockedCompanyAsync();

        (await FoundAsync(company)).Should().BeEmpty();
    }

    [Theory]
    [InlineData("UPDATE inventory.stock_balances SET quantity = quantity + 1", "quantity")]
    [InlineData("UPDATE inventory.stock_balances SET value = value + 1", "value")]
    [InlineData("UPDATE inventory.stock_lots SET quantity = quantity + 1", "lot")]
    [InlineData("DELETE FROM inventory.stock_serials WHERE serial = 'SN-1'", "serials")]
    [InlineData("UPDATE inventory.stock_placements SET quantity = quantity + 1", "placed")]
    [InlineData("UPDATE inventory.stock_placements SET quantity = quantity + 1 WHERE lot = 'L-1'", "placed-lot")]
    [InlineData("UPDATE inventory.stock_balances SET quantity = 0", "empty-value")]
    public async Task A_difference_between_the_stock_and_its_ledger_is_found_in_that_company_only(string damage, string kind)
    {
        var damaged = await StockedCompanyAsync();
        var untouched = await StockedCompanyAsync();
        await ExecuteAsync(damaged, damage);

        var found = await FoundAsync(damaged);

        found.Select(difference => difference.Kind).Should().Contain(kind);
        (await FoundAsync(untouched)).Should().BeEmpty();
    }

    [Theory]
    [InlineData("1", "returned", 1, 2)]
    [InlineData("0.5", "returned-value", 4, 5)]
    public async Task More_come_back_than_left_is_found(string quantity, string kind, int expected, int actual)
    {
        var (store, issue) = await IssuedAsync();
        await store.ReturnAsync(issue, new { line = 0, quantity = 1 });
        (await store.DifferencesAsync()).Should().BeEmpty();

        // Posted behind the application's back: one more of the line, or a part of one worth more than was left.
        await ExecuteAsync(new Company(store.Company), $$"""
            INSERT INTO inventory.stock_returns (id, tenant_id, warehouse_id, issue_id, currency, lines, returned_at)
            SELECT gen_random_uuid(), tenant_id, warehouse_id, id, currency, '[{"Line":0,"Quantity":{{quantity}},"Value":1}]', now() FROM inventory.stock_issues
            """);

        var found = (await store.DifferencesAsync()).Single(difference => difference.Kind == kind);
        (found.SubjectId, found.Expected, found.Actual).Should().Be((issue, expected, actual));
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

    [Theory]
    [InlineData("INSERT INTO inventory.transit_entries SELECT gen_random_uuid(), tenant_id, transfer_id, line, item_id, 1, unit, 0, currency, lot, serial, now() FROM inventory.transit_entries", "transfer")]
    [InlineData("INSERT INTO inventory.transit_entries SELECT gen_random_uuid(), tenant_id, transfer_id, line, item_id, 0, unit, 1, currency, lot, serial, now() FROM inventory.transit_entries", "transfer-value")]
    [InlineData("UPDATE inventory.stock_transfers SET status = 4", "on-road")]
    public async Task Goods_on_the_road_that_do_not_match_what_left_are_found(string damage, string kind)
    {
        var road = await TransferDriver.StartAsync(host);
        var item = await road.Sender.ItemAsync("FILTRE");
        await road.Sender.ReceiveAsync(new { itemId = item, quantity = 3, unitPrice = 4 });
        var transfer = await road.SendAsync(new { itemId = item, quantity = 2 });
        (await road.Sender.DifferencesAsync()).Should().BeEmpty();

        await ExecuteAsync(new Company(road.Sender.Company), damage);

        (await road.Sender.DifferencesAsync()).Should().Contain(difference => difference.Kind == kind && difference.SubjectId == transfer);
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

        await ExecuteAsync(new Company(road.Sender.Company), damage);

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

    private async Task<IReadOnlyList<StockDifference>> FoundAsync(Company company)
    {
        var run = await host.Services.GetRequiredService<StockLedgerCheck>().RunAsync(Ct);
        run.Failed.Should().Be(0);
        return run.Found.GetValueOrDefault(company.Id) ?? [];
    }

    private async Task ExecuteAsync(Company company, string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{company.Id}', true)", connection, transaction))
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }

        await using var damage = new NpgsqlCommand(sql, connection, transaction);
        (await damage.ExecuteNonQueryAsync(Ct)).Should().BeGreaterThan(0);
        await transaction.CommitAsync(Ct);
    }

    /// <summary>A company with a store that has a bin, and one item of each kind of tracking received into it.</summary>
    private async Task<Company> StockedCompanyAsync()
    {
        var slug = $"t-{Guid.NewGuid():N}"[..20];
        var company = new Company(await CreatedAsync(At("/api/v1/tenancy/tenants"), new Caller(TestTokens.ForPlatformOperator()), new { slug, name = $"Carrière {slug}" }));
        var store = await CreatedAsync(At($"{Api}/warehouses"), company.Admin, new { siteId = host.Sites.Add(), name = "Magasin", kind = "site" });
        var bin = await CreatedAsync(At($"{Api}/warehouses/{store}/bins"), company.Admin, new { code = "A-01" });
        var plain = await CreatedAsync(At($"{Api}/items"), company.Admin, new { code = "HUILE", name = "Huile", category = "lubricant", unit = "l", tracking = "none" });
        var lot = await CreatedAsync(At($"{Api}/items"), company.Admin, new { code = "GRAISSE", name = "Graisse", category = "lubricant", unit = "kg", tracking = "lot" });
        var serial = await CreatedAsync(At($"{Api}/items"), company.Admin, new { code = "INJ", name = "Injecteur", category = "spare-part", unit = "pcs", tracking = "serial" });
        var received = await SendAsync(HttpMethod.Post, At($"{Api}/warehouses/{store}/receipts"), company.Admin, new
        {
            supplier = "Comptoir",
            reference = "BL-1",
            receivedOn = "2026-12-01",
            lines = new object[]
            {
                new { itemId = plain, quantity = 4, unitPrice = 2, binId = bin },
                new { itemId = lot, quantity = 3, unitPrice = 5, lot = "L-1", binId = bin },
                new { itemId = serial, quantity = 2, unitPrice = 450, serials = Pieces, binId = bin },
            },
        });
        received.StatusCode.Should().Be(HttpStatusCode.Created);
        return company;
    }

    private static Uri At(string path) => new(path, UriKind.Relative);

    private async Task<Guid> CreatedAsync(Uri path, Caller caller, object body)
    {
        var response = await SendAsync(HttpMethod.Post, path, caller, body);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("id").GetGuid();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri path, Caller caller, object body)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", caller.Token);
        return await host.Client.SendAsync(request, Ct);
    }
}
