using System.Globalization;
using System.Net;
using System.Text.Json;
using Karry.Testing;

namespace Karry.Host.IntegrationTests;

/// <summary>
/// What a weighbridge desk downloads to issue tickets offline (P3.5 slice 2, ADR-0045 §4): the company's trucks, the
/// customers who may load at its site, the active products and the site's price versions in force and coming. A
/// field tablet gets none of them, and no desk gets another company's.
/// </summary>
[Trait("Story", "US-P3-WB-01")]
public sealed class DeskSyncTests(SyncHost host) : IClassFixture<SyncHost>
{
    private const string Changes = "/api/v1/sync/changes";

    private static readonly string[] DeskCollections = ["trucks", "customers", "products", "prices"];

    private static string Day(int days) => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task A_desk_gets_the_trucks_its_site_s_customers_the_products_and_the_prices_in_force_and_coming()
    {
        var a = await host.CompanyAsync("desk-a");
        var seeded = await SeedAsync(a);
        var other = await SeedAsync(host.B);
        using var desk = await host.TabletAsync(a, "weighbridge");

        var changes = (await PullAsync(desk)).GetProperty("changes");

        Ids(changes, "trucks").Should().Equal(seeded.Truck);
        var truck = Rows(changes, "trucks").Single();
        truck.GetProperty("plateKey").GetString().Should().Be("TN123A4567");
        Number(truck, "tareKg").Should().Be(14_250m, "masses in kg");
        Number(truck, "maxPayloadKg").Should().Be(26_000m);
        truck.GetProperty("status").GetString().Should().Be("active");
        Ids(changes, "customers").Should().Equal(seeded.Customer);
        var customer = Rows(changes, "customers").Single();
        customer.GetProperty("basis").GetString().Should().Be("t");
        customer.GetProperty("blocked").GetBoolean().Should().BeTrue();
        customer.GetProperty("blockedReason").GetString().Should().Be("Impayés");
        Ids(changes, "products").Should().Equal(seeded.Product);
        Rows(changes, "products").Single().GetProperty("saleUnit").GetString().Should().Be("t");
        changes.GetProperty("prices").GetProperty("replace").GetBoolean().Should().BeTrue();
        Rows(changes, "prices").Select(p => p.GetProperty("effectiveFrom").GetString()).Should().Equal(Day(0), Day(3));
        Number(Rows(changes, "prices").First().GetProperty("lines")[0], "unitPrice").Should().Be(30.5m);
        foreach (var id in new[] { other.Truck, other.Customer, other.Product, seeded.SouthCustomer })
        {
            changes.GetRawText().Should().NotContain(id.ToString());
        }
    }

    [Fact]
    public async Task A_field_tablet_gets_none_of_the_desk_s_collections()
    {
        await SeedAsync(host.A);
        using var tablet = await host.TabletAsync(host.A);

        var changes = (await PullAsync(tablet)).GetProperty("changes");

        foreach (var collection in DeskCollections)
        {
            changes.TryGetProperty(collection, out _).Should().BeFalse(collection);
        }
    }

    [Fact]
    public async Task A_desk_s_delta_removes_an_archived_truck_and_product_and_a_customer_of_another_site()
    {
        var a = await host.CompanyAsync("desk-c");
        var seeded = await SeedAsync(a);
        using var desk = await host.TabletAsync(a, "weighbridge");
        var cursor = (await PullAsync(desk)).GetProperty("cursor").GetString()!;
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        var admin = host.Admin(a);

        await Ok(host.SendAsync(HttpMethod.Post, $"/api/v1/weighbridge/trucks/{seeded.Truck}/archive", admin));
        await Ok(host.SendAsync(HttpMethod.Post, $"/api/v1/sales/products/{seeded.Product}/archive", admin));
        await Ok(host.SendAsync(HttpMethod.Post, $"/api/v1/sales/customers/{seeded.Customer}/unblock", admin));

        var changes = (await PullAsync(desk, cursor)).GetProperty("changes");

        Removes(changes, "trucks").Should().Contain(seeded.Truck);
        Removes(changes, "products").Should().Contain(seeded.Product);
        Removes(changes, "customers").Should().Contain(seeded.SouthCustomer, "it loads at South only");
        Ids(changes, "customers").Should().Contain(seeded.Customer);
        Rows(changes, "customers").Single(c => c.GetProperty("id").GetGuid() == seeded.Customer).GetProperty("blocked").GetBoolean().Should().BeFalse();
        Rows(changes, "prices").Should().HaveCount(2, "prices come whole at every pull");
    }

    /// <summary>A truck, a blocked customer of North and one of South, a product, and North's price versions.</summary>
    private async Task<Seeded> SeedAsync(Company company)
    {
        var admin = host.Admin(company);
        var truck = await CreatedAsync("/api/v1/weighbridge/trucks", admin, new
        {
            plate = "TN 123 A 4567",
            tare = new { kg = 14_250m, on = Day(-1), method = "weighed" },
            maxPayloadKg = 26_000m,
        });
        var customer = await CreatedAsync("/api/v1/sales/customers", admin, Customer("CLI-N", company.North));
        var south = await CreatedAsync("/api/v1/sales/customers", admin, Customer("CLI-S", company.South));
        await Ok(host.SendAsync(HttpMethod.Post, $"/api/v1/sales/customers/{customer}/block", admin, new { reason = "Impayés" }));
        var product = await CreatedAsync("/api/v1/sales/products", admin, new { code = "G-0/31", name = "Grave 0/31.5", materialId = company.Material, saleUnit = "t" });
        foreach (var (starts, price) in new[] { (0, 30.5m), (3, 32m) })
        {
            await CreatedAsync("/api/v1/sales/price-lists", admin, new
            {
                siteId = company.North,
                customerId = (Guid?)null,
                currency = "tnd",
                effectiveFrom = Day(starts),
                lines = new[] { new { productId = product, unitPrice = price } },
            });
        }

        // Another site's list never reaches North's desk.
        await CreatedAsync("/api/v1/sales/price-lists", admin, new
        {
            siteId = company.South,
            customerId = (Guid?)null,
            currency = "tnd",
            effectiveFrom = Day(0),
            lines = new[] { new { productId = product, unitPrice = 99m } },
        });
        return new Seeded(truck, customer, south, product);
    }

    private static object Customer(string code, Guid site) => new
    {
        code,
        legalName = $"Client {code}",
        addresses = new[] { new { kind = "billing", line1 = "1 rue du Port", city = "Bizerte", country = "tn" } },
        contacts = Array.Empty<object>(),
        paymentTermsDays = 30,
        basis = "t",
        allowedSiteIds = new[] { site },
    };

    private async Task<Guid> CreatedAsync(string path, string token, object body)
    {
        var response = await host.SendAsync(HttpMethod.Post, path, token, body);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.Created, text);
        return JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> PullAsync(TestTablet tablet, string? cursor = null)
    {
        var response = await tablet.SendAsync(HttpMethod.Get, cursor is null ? Changes : $"{Changes}?cursor={Uri.EscapeDataString(cursor)}");
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>A decimal as the API writes it (a string, or a number).</summary>
    private static decimal Number(JsonElement row, string name)
    {
        var value = row.GetProperty(name);
        return value.ValueKind == JsonValueKind.String ? decimal.Parse(value.GetString()!, CultureInfo.InvariantCulture) : value.GetDecimal();
    }

    private static List<JsonElement> Rows(JsonElement changes, string collection) =>
        [.. changes.GetProperty(collection).GetProperty("upserts").EnumerateArray()];

    private static IEnumerable<Guid> Ids(JsonElement changes, string collection) => Rows(changes, collection).Select(r => r.GetProperty("id").GetGuid());

    private static IEnumerable<Guid> Removes(JsonElement changes, string collection) =>
        changes.GetProperty(collection).GetProperty("removes").EnumerateArray().Select(r => r.GetGuid());

    private static async Task Ok(Task<HttpResponseMessage> call)
    {
        var response = await call;
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private sealed record Seeded(Guid Truck, Guid Customer, Guid SouthCustomer, Guid Product);
}
