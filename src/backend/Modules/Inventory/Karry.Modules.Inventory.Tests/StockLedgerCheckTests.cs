using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Inventory.Application;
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
    public async Task A_difference_between_the_stock_and_its_ledger_is_found_in_that_company_only(string damage, string kind)
    {
        var damaged = await StockedCompanyAsync();
        var untouched = await StockedCompanyAsync();
        await ExecuteAsync(damaged, damage);

        var found = await FoundAsync(damaged);

        found.Select(difference => difference.Kind).Should().Contain(kind);
        (await FoundAsync(untouched)).Should().BeEmpty();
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
