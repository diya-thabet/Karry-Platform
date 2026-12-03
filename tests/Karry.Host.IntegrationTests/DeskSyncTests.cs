using System.Globalization;
using System.Net;
using System.Text.Json;
using Karry.Testing;

namespace Karry.Host.IntegrationTests;

/// <summary>
/// What a weighbridge desk downloads to issue tickets offline (P3.5 slice 2, ADR-0045 §4): the company's trucks, the
/// customers who may load at its site, the active products, the site's price versions in force and coming, and what its
/// field users may read there (slice 5c). A field tablet gets none of them, and no desk gets another company's.
/// </summary>
[Trait("Story", "US-P3-WB-01")]
public sealed class DeskSyncTests(SyncHost host) : IClassFixture<SyncHost>
{
    private const string Changes = "/api/v1/sync/changes";

    private static readonly string[] DeskCollections = ["trucks", "customers", "products", "prices", "fieldAccess", "reversals"];

    private static string Day(int days) => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task A_desk_gets_the_trucks_its_site_s_customers_the_products_and_the_prices_in_force_and_coming()
    {
        var a = await host.CompanyAsync("desk-a");
        var seeded = await SeedAsync(a);
        var other = await SeedAsync(host.B);
        using var desk = await host.TabletAsync(a, "weighbridge");

        var changes = new DeskChanges(await PullAsync(desk));

        changes.Trucks.Ids.Should().Equal(seeded.Truck);
        var truck = changes.Trucks.Rows.Single();
        truck.GetProperty("plateKey").GetString().Should().Be("TN123A4567");
        Number(truck.GetProperty("tareKg")).Should().Be(14_250m, "masses in kg");
        Number(truck.GetProperty("maxPayloadKg")).Should().Be(26_000m);
        truck.GetProperty("status").GetString().Should().Be("active");
        changes.Customers.Ids.Should().Equal(seeded.Customer);
        var customer = changes.Customers.Rows.Single();
        customer.GetProperty("basis").GetString().Should().Be("t");
        customer.GetProperty("blocked").GetBoolean().Should().BeTrue();
        customer.GetProperty("blockedReason").GetString().Should().Be("Impayés");
        changes.Products.Ids.Should().Equal(seeded.Product);
        changes.Products.Rows.Single().GetProperty("saleUnit").GetString().Should().Be("t");
        changes.Prices.Replace.Should().BeTrue();
        changes.Prices.Rows.Select(p => p.GetProperty("effectiveFrom").GetString()).Should().Equal(Day(0), Day(3));
        Number(changes.Prices.Rows[0].GetProperty("lines")[0].GetProperty("unitPrice")).Should().Be(30.5m);
        changes.FieldAccess.Replace.Should().BeTrue("who may read a price is sent whole at every pull");
        changes.FieldAccess.Rows.Should().AllSatisfy(r => r.GetProperty("reads").ValueKind.Should().Be(JsonValueKind.Array));
        foreach (var id in new[] { other.Truck, other.Customer, other.Product, seeded.SouthCustomer })
        {
            changes.Raw.Should().NotContain(id.ToString());
        }
    }

    [Fact]
    public async Task A_field_tablet_gets_none_of_the_desk_s_collections()
    {
        await SeedAsync(host.A);
        using var tablet = await host.TabletAsync(host.A);

        var changes = (await PullAsync(tablet)).GetProperty("changes");

        changes.EnumerateObject().Select(c => c.Name).Should().NotIntersectWith(DeskCollections);
    }

    [Fact]
    public async Task A_desk_s_delta_removes_an_archived_truck_and_product_and_a_customer_of_another_site()
    {
        var a = await host.CompanyAsync("desk-c");
        var seeded = await SeedAsync(a);
        using var desk = await host.TabletAsync(a, "weighbridge");
        var cursor = (await PullAsync(desk)).GetProperty("cursor").GetString()!;
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        var admin = new Admin(host, a);

        await admin.PostAsync($"/api/v1/weighbridge/trucks/{seeded.Truck}/archive");
        await admin.PostAsync($"/api/v1/sales/products/{seeded.Product}/archive");
        await admin.PostAsync($"/api/v1/sales/customers/{seeded.Customer}/unblock");

        var changes = new DeskChanges(await PullAsync(desk, cursor));

        changes.Trucks.Removes.Should().Contain(seeded.Truck);
        changes.Products.Removes.Should().Contain(seeded.Product);
        changes.Customers.Removes.Should().Contain(seeded.SouthCustomer, "it loads at South only");
        changes.Customers.Ids.Should().Contain(seeded.Customer);
        changes.Customers.Rows.Single(c => c.GetProperty("id").GetGuid() == seeded.Customer).GetProperty("blocked").GetBoolean().Should().BeFalse();
        changes.Prices.Rows.Should().HaveCount(2, "prices come whole at every pull");
    }

    /// <summary>A truck, a blocked customer of North and one of South, a product, and North's price versions.</summary>
    private async Task<Seeded> SeedAsync(Company company)
    {
        var admin = new Admin(host, company);
        var truck = await admin.CreateAsync("/api/v1/weighbridge/trucks", new
        {
            plate = "TN 123 A 4567",
            tare = new { kg = 14_250m, on = Day(-1), method = "weighed" },
            maxPayloadKg = 26_000m,
        });
        var customer = await admin.CreateAsync("/api/v1/sales/customers", Customer("CLI-N", company.North));
        var south = await admin.CreateAsync("/api/v1/sales/customers", Customer("CLI-S", company.South));
        await admin.PostAsync($"/api/v1/sales/customers/{customer}/block", new { reason = "Impayés" });
        var product = await admin.CreateAsync("/api/v1/sales/products", new { code = "G-0/31", name = "Grave 0/31.5", materialId = company.Material, saleUnit = "t" });
        foreach (var (starts, price) in new[] { (0, 30.5m), (3, 32m) })
        {
            await admin.CreateAsync("/api/v1/sales/price-lists", new
            {
                siteId = company.North,
                customerId = (Guid?)null,
                currency = "tnd",
                effectiveFrom = Day(starts),
                lines = new[] { new { productId = product, unitPrice = price } },
            });
        }

        // Another site's list never reaches North's desk.
        await admin.CreateAsync("/api/v1/sales/price-lists", new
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

    private static async Task<JsonElement> PullAsync(TestTablet tablet, string? cursor = null)
    {
        var response = await tablet.SendAsync(HttpMethod.Get, cursor is null ? Changes : $"{Changes}?cursor={Uri.EscapeDataString(cursor)}");
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>A decimal as the API writes it (a string, or a number).</summary>
    private static decimal Number(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? decimal.Parse(value.GetString()!, CultureInfo.InvariantCulture) : value.GetDecimal();

    private sealed record Seeded(Guid Truck, Guid Customer, Guid SouthCustomer, Guid Product);

    /// <summary>The company's Tenant Admin changing data through the API.</summary>
    private sealed class Admin(SyncHost host, Company company)
    {
        private readonly string token = host.Admin(company);

        public async Task<Guid> CreateAsync(string path, object body)
        {
            var response = await host.SendAsync(HttpMethod.Post, path, token, body);
            var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            response.StatusCode.Should().Be(HttpStatusCode.Created, text);
            return JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
        }

        public async Task PostAsync(string path, object? body = null)
        {
            var response = await host.SendAsync(HttpMethod.Post, path, token, body);
            response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
    }

    /// <summary>The desk's four collections of one pull.</summary>
    private sealed class DeskChanges(JsonElement set)
    {
        private readonly JsonElement changes = set.GetProperty("changes");

        public string Raw => changes.GetRawText();

        public DeskCollection Trucks => new(changes.GetProperty("trucks"));

        public DeskCollection Customers => new(changes.GetProperty("customers"));

        public DeskCollection Products => new(changes.GetProperty("products"));

        public DeskCollection Prices => new(changes.GetProperty("prices"));

        public DeskCollection FieldAccess => new(changes.GetProperty("fieldAccess"));
    }

    /// <summary>One collection of a pull: its rows, their IDs, the IDs to drop, and whether it is whole.</summary>
    private sealed class DeskCollection(JsonElement collection)
    {
        public List<JsonElement> Rows => [.. collection.GetProperty("upserts").EnumerateArray()];

        public IEnumerable<Guid> Ids => Rows.Select(r => r.GetProperty("id").GetGuid());

        public IEnumerable<Guid> Removes => collection.GetProperty("removes").EnumerateArray().Select(r => r.GetGuid());

        public bool Replace => collection.GetProperty("replace").GetBoolean();
    }
}
