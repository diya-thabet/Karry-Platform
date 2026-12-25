using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Idempotency;
using Karry.Modules.Sales.Application;
using Karry.Modules.Sales.Contracts;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Sales.Tests;

/// <summary>
/// The demo seed of a weighbridge site (P3.5 slice 9a): a product sold per tonne, a customer who may load at the site and
/// the site's price list, through the real operations as the seed's Tenant Admin, ledgered, once.
/// </summary>
[Trait("Story", "US-P3-WB-01")]
public sealed class DemoSalesTests(SalesHost host) : IClassFixture<SalesHost>
{
    private static readonly DemoSale Demo = new("CAR-KAK", "0/31.5", "XOF", 95_000m);

    private static readonly object Site = new
    {
        code = "CAR-KAK",
        name = "Carrière de Kakoulima",
        type = "quarry",
        address = new { line = "Route de Dubréka", city = "Dubréka", region = "Kindia", postalCode = (string?)null, country = "GN" },
        location = new { latitude = 9.79, longitude = -13.43 },
        boundary = (object?)null,
        timeZone = "Africa/Conakry",
        currency = (string?)null,
    };

    private static readonly object Material = new
    {
        code = "0/31.5",
        name = "Grave 0/31.5",
        kind = "product",
        densities = new { loose = 1.70m, compacted = 2.25m, moisture = 0.03m },
        effectiveFrom = "2026-01-01",
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Seeds_a_product_a_customer_and_the_sites_price_list_in_the_ledger_once()
    {
        var (tenant, token) = await TenantAsync();
        var site = await CreatedAsync("/api/v1/organization/sites", token, Site);
        await CreatedAsync("/api/v1/materials", token, Material);

        (await SeedAsync(tenant)).Should().Be(3);
        (await SeedAsync(tenant)).Should().Be(0, "a company that has products is left as it is");

        (await ScalarAsync($"SELECT string_agg(event_type, ',' ORDER BY seq) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND payload::jsonb->>'actor' = '{DemoCaller.Actor}'"))
            .Should().Be("sales.product_created.v1,sales.customer_created.v1,sales.price_list_created.v1");
        (await QuoteAsync(tenant, site)).Should().Be(95_000m, "the site's price for the product, to any customer");
    }

    private async Task<int> SeedAsync(Guid tenant)
    {
        await using var scope = host.Services.CreateAsyncScope();
        DemoCaller.ActAsTenantAdmin(scope.ServiceProvider, new TenantId(tenant));
        return await scope.ServiceProvider.GetRequiredService<DemoSalesSeeder>().SeedAsync(Demo, Ct);
    }

    private async Task<decimal> QuoteAsync(Guid tenant, Guid site)
    {
        await using var scope = host.Services.CreateAsyncScope();
        DemoCaller.ActAsTenantAdmin(scope.ServiceProvider, new TenantId(tenant));
        var product = (await scope.ServiceProvider.GetRequiredService<ProductOperations>().ListAsync(includeArchived: false, Ct)).Single();
        var quote = await scope.ServiceProvider.GetRequiredService<PriceListOperations>().QuoteAsync(new PriceQuery(site, CustomerId: null, product.Id.Value, DateTimeOffset.UtcNow), Ct);
        return quote.Value.UnitPrice;
    }

    private async Task<Guid> CreatedAsync(string path, string token, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        request.Headers.Authorization = new("Bearer", token);
        using var response = await host.Client.SendAsync(request, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("id").GetGuid();
    }

    private async Task<(Guid Tenant, string Token)> TenantAsync()
    {
        var slug = $"s-{Guid.NewGuid():N}"[..20];
        var tenant = await CreatedAsync("/api/v1/tenancy/tenants", TestTokens.ForPlatformOperator(), new { slug, name = $"Carrière {slug}" });
        return (tenant, TestTokens.ForTenant(tenant));
    }

    private async Task<string?> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (await command.ExecuteScalarAsync(Ct)) as string;
    }
}
