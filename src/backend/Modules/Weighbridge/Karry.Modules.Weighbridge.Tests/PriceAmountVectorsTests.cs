using System.Globalization;
using System.Text.Json;
using Karry.Modules.Weighbridge.Domain;
using Karry.Testing;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>
/// A ticket's amount for a customer invoiced per tonne is exactly what <c>tests/vectors/price-preview.json</c> says, the
/// file the weighbridge desk's <c>priceRules.test.ts</c> reads too, so the amount a desk previews is the ticket's
/// (ADR-0045 §10): unit price × net tonnes, rounded half away from zero to the currency's minor units.
/// </summary>
[Trait("Story", "US-P3-WB-01")]
public sealed class PriceAmountVectorsTests
{
    private static readonly JsonElement Amounts =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(PostgresServer.RepositoryRoot(), "tests", "vectors", "price-preview.json"))).RootElement.GetProperty("amounts");

    public static TheoryData<string> Names() => [.. Amounts.EnumerateArray().Select(c => c.GetProperty("name").GetString()!)];

    [Theory]
    [MemberData(nameof(Names))]
    public void The_ticket_amount_is_the_vector_s(string name)
    {
        var vector = Amounts.EnumerateArray().Single(c => c.GetProperty("name").GetString() == name);
        var price = new FrozenPrice(Guid.NewGuid(), Decimal(vector, "unitPrice"), vector.GetProperty("currency").GetString()!);

        var amounts = TicketRules.Amounts(vector.GetProperty("netKg").GetDecimal(), new TicketSale(TicketBasis.Tonnes, price, Density: null));

        amounts.Value.Amount.Should().Be(Decimal(vector, "amount"));
    }

    private static decimal Decimal(JsonElement vector, string property) =>
        decimal.Parse(vector.GetProperty(property).GetString()!, CultureInfo.InvariantCulture);
}
