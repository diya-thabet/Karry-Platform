using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Devices;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>
/// Issuing a scale ticket (US-P3-WB-01, ADR-0044) on PostgreSQL with Sales, Materials and the numbering: the truck's
/// tare, the customer's basis and status, the price at the second pass frozen, the density in force, the desk's number
/// consumed with the ticket; the ticket then never changes, and the portal reads it on the caller's sites.
/// </summary>
[Trait("Story", "US-P3-WB-01")]
public sealed class TicketIssuingTests(WeighbridgeHost host) : IClassFixture<WeighbridgeHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Today => DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    [Trait("TestCase", "TC-P3-WB-001")]
    public async Task A_ticket_takes_the_desks_next_number_its_price_and_is_read_on_the_portal()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);

        var ticket = await IssueAsync(quarry, Draft(quarry, TicketNumber.Final(block.First)));

        ticket.IsSuccess.Should().BeTrue(ticket.IsSuccess ? null : ticket.Error.Code);
        (ticket.Value.Number, ticket.Value.Amounts.NetKg, ticket.Value.Amounts.Amount).Should().Be((block.First, 26_480m, 794.4m), "26.48 t × 30 TND");
        var read = await Json(await SendAsync(HttpMethod.Get, $"/api/v1/weighbridge/tickets/{ticket.Value.Id}", quarry.Office));
        (read.GetProperty("number").GetInt64(), read.GetProperty("unitPrice").GetDecimal(), read.GetProperty("currency").GetString()).Should().Be((block.First, 30m, "TND"));
        (await Json(await SendAsync(HttpMethod.Get, "/api/v1/weighbridge/tickets", quarry.Office))).GetProperty("items").GetArrayLength().Should().Be(1);
        var again = await IssueAsync(quarry, Draft(quarry, TicketNumber.Final(block.First)));
        again.Error!.Code.Should().Be("weighbridge.number_out_of_order", "the block's number was consumed with the first ticket");
        (await IssueAsync(quarry, Draft(quarry, TicketNumber.Final(block.First + 1)))).IsSuccess.Should().BeTrue();
        (await LedgerAsync(quarry.Tenant)).Should().Contain("weighbridge.ticket_issued.v1");
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-002")]
    public async Task A_customer_invoiced_in_loose_m3_is_priced_on_the_volume_with_the_density_in_force()
    {
        var quarry = await QuarryAsync(Basis.LooseCubicMetres);
        var block = await quarry.ReserveAsync(host);

        var ticket = (await IssueAsync(quarry, Draft(quarry, TicketNumber.Final(block.First)))).Value;

        ticket.Sale.Basis.Should().Be(TicketBasis.CubicMetresLoose);
        ticket.Sale.Density.Should().Be(new DensityVersion(quarry.Material, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-30), 1.50m, 0.02m));
        ticket.Amounts.CubicMetresLoose.Should().Be(17.307m, "26.48 t / (1.5 × 1.02) = 17.3072 m³, to the litre");
        ticket.Amounts.Amount.Should().Be(519.21m, "17.307 m³ × 30 TND");
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-003")]
    public async Task The_ticket_keeps_the_price_it_was_issued_at_when_a_new_price_follows()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        var ticket = (await IssueAsync(quarry, Draft(quarry, TicketNumber.Final(block.First)))).Value;

        var tomorrow = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        (await SendAsync(HttpMethod.Post, "/api/v1/sales/price-lists", quarry.Office, PriceList(quarry, 45m, tomorrow))).StatusCode.Should().Be(HttpStatusCode.Created);

        var read = await Json(await SendAsync(HttpMethod.Get, $"/api/v1/weighbridge/tickets/{ticket.Id}", quarry.Office));
        (read.GetProperty("unitPrice").GetDecimal(), read.GetProperty("amount").GetDecimal()).Should().Be((30m, 794.4m));
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-015")]
    public async Task A_blocked_customer_gets_a_ticket_only_on_an_override_which_the_ticket_carries()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        (await SendAsync(HttpMethod.Post, $"/api/v1/sales/customers/{quarry.Customer}/block", quarry.Office, new { reason = "Factures impayées" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await IssueAsync(quarry, Draft(quarry, TicketNumber.Final(block.First)))).Error.Should().Be(TicketRules.CustomerBlocked);
        var served = await IssueAsync(quarry, Draft(quarry, TicketNumber.Final(block.First)) with { Override = new CustomerOverride("site-manager-1", "Paid in cash") });

        served.Value.Flags.Should().Equal(TicketFlags.BlockedCustomerOverride);
        served.Value.Number.Should().Be(block.First, "a refused ticket consumed no number");
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-018")]
    public async Task A_number_the_desk_does_not_hold_or_a_provisional_number_under_online_only_is_refused()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);

        (await IssueAsync(quarry, Draft(quarry, TicketNumber.Final(block.Last + 1)))).Error.Should().Be(TicketIssuing.NumberNotHeld);
        (await IssueAsync(quarry, Draft(quarry, TicketNumber.Final(block.First + 1)))).Error!.Code.Should().Be("weighbridge.number_out_of_order");
        var provisional = Draft(quarry, new TicketNumber(null, NumberingRules.Provisional(quarry.Desk.Id, 1)));
        (await IssueAsync(quarry, provisional)).Error.Should().Be(NumberingRules.NoNumber);

        await ExecuteAsync($"INSERT INTO weighbridge.numbering_settings (id, tenant_id, policy, changed_at) VALUES (gen_random_uuid(), '{quarry.Tenant}', 'ProvisionalAllowed', now())");
        var offline = (await IssueAsync(quarry, provisional)).Value;
        (offline.Number, offline.ProvisionalNumber).Should().Be((null, provisional.Number.Provisional));
    }

    [Fact]
    public async Task In_the_database_a_ticket_never_changes_or_goes_and_only_a_provisional_one_gets_its_number()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        var numbered = (await IssueAsync(quarry, Draft(quarry, TicketNumber.Final(block.First)))).Value;
        await ExecuteAsync($"INSERT INTO weighbridge.numbering_settings (id, tenant_id, policy, changed_at) VALUES (gen_random_uuid(), '{quarry.Tenant}', 'ProvisionalAllowed', now())");
        var provisional = (await IssueAsync(quarry, Draft(quarry, new TicketNumber(null, NumberingRules.Provisional(quarry.Desk.Id, 9))))).Value;

        foreach (var sql in new[]
        {
            $"UPDATE weighbridge.scale_tickets SET net_kg = 1 WHERE id = '{numbered.Id}'",
            $"UPDATE weighbridge.scale_tickets SET number = 99 WHERE id = '{numbered.Id}'",
            $"UPDATE weighbridge.scale_tickets SET number = 99, amount = 0 WHERE id = '{provisional.Id}'",
            $"DELETE FROM weighbridge.scale_tickets WHERE id = '{numbered.Id}'",
        })
        {
            var refused = async () => await ExecuteAsync(sql);
            await refused.Should().ThrowAsync<PostgresException>(sql);
        }

        await ExecuteAsync($"UPDATE weighbridge.scale_tickets SET number = 99 WHERE id = '{provisional.Id}'");
    }

    private async Task<Karry.SharedKernel.Results.Result<ScaleTicket>> IssueAsync(Quarry quarry, TicketDraft draft)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(quarry.Tenant));
        return await scope.ServiceProvider.GetRequiredService<TicketIssuing>()
            .IssueAsync(new DeviceCaller(quarry.Desk.Id, quarry.Site, Revoked: false), draft, Ct);
    }

    /// <summary>A truck of the quarry, empty at 14 250 kg then full at 40 730 kg, signed by one weighmaster.</summary>
    private static TicketDraft Draft(Quarry quarry, TicketNumber number)
    {
        var at = DateTimeOffset.UtcNow.AddMinutes(-30);
        var photo = "sha256:" + new string('a', 64);
        return new TicketDraft
        {
            Number = number,
            Weighmaster = Guid.CreateVersion7(),
            Parties = new TicketParties { TruckId = quarry.Truck, Driver = "Karim", CustomerId = quarry.Customer, ProductId = quarry.Product },
            Weighing = new TicketWeighing(TicketDirection.Outbound, new Pass(14_250m, at, WeightSource.Manual, photo), new Pass(40_730m, at.AddMinutes(20), WeightSource.Manual, photo)),
        };
    }

    private enum Basis
    {
        Tonnes,
        LooseCubicMetres,
    }

    /// <summary>A company with a site, a gravel fraction and its product, a customer, a site price of 30 TND, a truck and a desk.</summary>
    private sealed record Quarry(Guid Tenant, Office Office, Guid Site, TestTablet Desk)
    {
        public Guid Material { get; init; }

        public Guid Product { get; init; }

        public Guid Customer { get; init; }

        public Guid Truck { get; init; }

        public async Task<(long First, long Last)> ReserveAsync(WeighbridgeHost on)
        {
            var response = await Desk.SendAsync(HttpMethod.Post, "/api/v1/weighbridge/number-blocks", new { size = 5 });
            var block = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
            return (block.GetProperty("first").GetInt64(), block.GetProperty("last").GetInt64());
        }
    }

    private async Task<Quarry> QuarryAsync(Basis basis)
    {
        var slug = $"t-{Guid.NewGuid():N}"[..20];
        var tenant = (await Json(await SendAsync(HttpMethod.Post, "/api/v1/tenancy/tenants", new Office(TestTokens.ForPlatformOperator()), new { slug, name = $"Carrière {slug}" })))
            .GetProperty("id").GetGuid();
        var office = new Office(TestTokens.ForTenant(tenant));
        var site = await CreatedAsync("/api/v1/organization/sites", office, Site());
        var unit = basis == Basis.Tonnes ? "t" : "m3-loose";
        var material = await CreatedAsync("/api/v1/materials", office, Material());
        var quarry = new Quarry(tenant, office, site, host.Desk(tenant, site))
        {
            Material = material,
            Product = await CreatedAsync("/api/v1/sales/products", office, new { code = "G-8/16", name = "Gravier 8/16", materialId = material, saleUnit = unit }),
            Customer = await CreatedAsync("/api/v1/sales/customers", office, new { code = "CLI-1", legalName = "Bâtisseurs du Cap", basis = unit }),
            Truck = await CreatedAsync("/api/v1/weighbridge/trucks", office, new { plate = "123 TU 4567", tare = new { kg = 14_250m, on = Today, method = "weighed" } }),
        };
        (await SendAsync(HttpMethod.Post, "/api/v1/sales/price-lists", office, PriceList(quarry, 30m, Today))).StatusCode.Should().Be(HttpStatusCode.Created);
        return quarry;
    }

    private static object PriceList(Quarry quarry, decimal price, string from) => new
    {
        siteId = quarry.Site,
        currency = "tnd",
        effectiveFrom = from,
        lines = new[] { new { productId = quarry.Product, unitPrice = price } },
    };

    private static object Material() => new
    {
        code = "G-8/16",
        name = "Gravier 8/16",
        kind = "product",
        densities = new { loose = 1.50m, compacted = 1.75m, moisture = 0.02m },
        effectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    };

    private static object Site() => new
    {
        code = "NORD",
        name = "Carrière Nord",
        type = "quarry",
        address = new { line = "Route de Bizerte km 12", city = "Tunis", region = (string?)null, postalCode = "1000", country = "TN" },
        location = new { latitude = 36.8045, longitude = 10.0056 },
        boundary = (object?)null,
        timeZone = "UTC",
        currency = (string?)null,
    };

    private async Task<Guid> CreatedAsync(string path, Office office, object body)
    {
        var response = await SendAsync(HttpMethod.Post, path, office, body);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private async Task<string?> LedgerAsync(Guid tenant)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"SELECT string_agg(event_type, ',' ORDER BY seq) FROM audit.ledger_entries WHERE tenant_id = '{tenant}' AND event_type LIKE 'weighbridge.%'", connection);
        return await command.ExecuteScalarAsync(Ct) as string;
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Office who, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (method != HttpMethod.Get)
        {
            request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", who.Token);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    /// <summary>A person of the company's office, by their bearer token.</summary>
    private readonly record struct Office(string Token);
}
