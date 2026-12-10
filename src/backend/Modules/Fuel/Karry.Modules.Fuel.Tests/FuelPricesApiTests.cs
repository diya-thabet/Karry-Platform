using System.Net;
using Karry.Modules.Fuel.Domain;
using Karry.SharedKernel.Tenancy;
using Npgsql;

namespace Karry.Modules.Fuel.Tests;

/// <summary>The fuel price per month (ADR-0053 §3): set by who may handle money, never changed, every entry in the ledger.</summary>
[Trait("Story", "US-P3-INT-02")]
public sealed class FuelPricesApiTests(FuelHost host) : IClassFixture<FuelHost>
{
    private const string Prices = "/api/v1/fuel/prices";

    [Fact]
    public async Task A_price_is_listed_for_its_month_and_a_correction_is_a_new_entry()
    {
        var yard = await FuelYard.CreateAsync(host);

        (await yard.Admin.PostAsync(Prices, new { month = "2026-03-17", pricePerLitre = 1.25m, currency = "eur" })).StatusCode.Should().Be(HttpStatusCode.Created);
        (await yard.Admin.PostAsync(Prices, new { month = "2026-03-01", pricePerLitre = 1.3m, currency = "EUR" })).StatusCode.Should().Be(HttpStatusCode.Created);

        var listed = (await FuelYard.Json(await yard.Admin.GetAsync(Prices))).GetProperty("items").EnumerateArray().ToList();
        listed.Select(p => p.GetProperty("pricePerLitre").GetDecimal()).Should().Equal(1.3m, 1.25m);
        listed.Should().OnlyContain(p => p.GetProperty("month").GetString() == "2026-03-01" && p.GetProperty("currency").GetString() == "EUR");
        var change = async () => await ScalarAsync($"UPDATE fuel.prices SET price_per_litre = 1 WHERE tenant_id = '{yard.Tenant}' RETURNING 'x'");
        (await change.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Contain("append-only");
        (await ScalarAsync($"SELECT count(*)::text FROM audit.ledger_entries WHERE tenant_id = '{yard.Tenant}' AND event_type = 'fuel.price_set.v1'"))
            .Should().Be("2");
    }

    [Theory]
    [InlineData("2019-12-01", 1.2, "EUR", "fuel.price_month_invalid")]
    [InlineData("2126-01-01", 1.2, "EUR", "fuel.price_month_invalid")]
    [InlineData("2026-03-01", 0, "EUR", "fuel.price_invalid")]
    [InlineData("2026-03-01", 1.23456, "EUR", "fuel.price_invalid")]
    [InlineData("2026-03-01", 1.2, "EUO", "fuel.price_currency_invalid")]
    public async Task A_price_that_makes_no_sense_is_refused(string month, double price, string currency, string code)
    {
        var yard = await FuelYard.CreateAsync(host);

        var refused = await yard.Admin.PostAsync(Prices, new { month, pricePerLitre = (decimal)price, currency });

        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await FuelYard.Json(refused)).GetProperty("code").GetString().Should().Be(code);
    }

    [Fact]
    public async Task A_site_manager_and_an_attendant_neither_see_nor_set_prices()
    {
        var yard = await FuelYard.CreateAsync(host);

        foreach (var subject in new[] { FuelHost.SiteManager, FuelHost.Attendant })
        {
            var person = FuelYard.SignedIn(host, yard.Tenant, subject);
            (await person.GetAsync(Prices)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await person.PostAsync(Prices, new { month = "2026-03-01", pricePerLitre = 1m, currency = "EUR" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
    }

    [Fact]
    public void A_month_is_valued_at_its_latest_price_or_the_nearest_earlier_one()
    {
        var clock = new SteppingClock();
        FuelPrice Price(int month, decimal value)
        {
            return FuelPrice.Set(clock, new TenantId(Guid.NewGuid()), new PriceDraft { Month = new DateOnly(2026, month, 1), PricePerLitre = value, Currency = "EUR" }, null).Value;
        }

        var prices = new[] { Price(2, 1.1m), Price(4, 1.3m), Price(4, 1.4m) };

        FuelPrice.InForce(prices, new DateOnly(2026, 5, 1))!.PricePerLitre.Should().Be(1.4m);
        FuelPrice.InForce(prices, new DateOnly(2026, 3, 1))!.PricePerLitre.Should().Be(1.1m);
        FuelPrice.InForce(prices, new DateOnly(2026, 1, 1)).Should().BeNull();
    }

    /// <summary>A minute later at every look, so each entry is set after the one before.</summary>
    private sealed class SteppingClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 6, 15, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => now = now.AddMinutes(1);
    }

    private async Task<string> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }
}
