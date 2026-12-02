using System.Globalization;
using System.Text.Json;
using Karry.Modules.Sales.Domain;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.Time.Testing;

namespace Karry.Modules.Sales.Tests;

/// <summary>
/// The server resolves prices exactly as <c>tests/vectors/price-preview.json</c> says, the file the weighbridge desk's
/// <c>priceRules.test.ts</c> reads too, so the price a desk previews is the price the ticket freezes (ADR-0045 §10).
/// </summary>
[Trait("Story", "US-P3-SAL-02")]
public sealed class PriceVectorsTests
{
    private static readonly DateOnly FirstDay = new(2026, 12, 1);

    private static readonly JsonElement Resolution =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(PostgresServer.RepositoryRoot(), "tests", "vectors", "price-preview.json"))).RootElement.GetProperty("resolution");

    private static readonly Dictionary<string, Guid> Ids = new(StringComparer.Ordinal);

    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero));

    public static TheoryData<string> Names() => [.. Resolution.GetProperty("cases").EnumerateArray().Select(c => c.GetProperty("name").GetString()!)];

    [Theory]
    [MemberData(nameof(Names))]
    public void The_server_prices_each_case_as_the_vectors_say(string name)
    {
        var vector = Resolution.GetProperty("cases").EnumerateArray().Single(c => c.GetProperty("name").GetString() == name);
        var versions = Resolution.GetProperty("versions").EnumerateArray().ToDictionary(Version, v => v.GetProperty("name").GetString()!);

        var price = PriceRules.Resolve(versions.Keys, IdOf(vector.GetProperty("customer")), IdOf(vector.GetProperty("product"))!.Value,
            DateOnly.Parse(vector.GetProperty("date").GetString()!, CultureInfo.InvariantCulture));

        var expected = vector.GetProperty("expect");
        if (expected.ValueKind == JsonValueKind.Null)
        {
            price.Should().BeNull();
            return;
        }

        price.Should().NotBeNull();
        versions[price!.List].Should().Be(expected.GetProperty("version").GetString());
        price.Line.UnitPrice.Should().Be(decimal.Parse(expected.GetProperty("unitPrice").GetString()!, CultureInfo.InvariantCulture));
        price.Source.Should().Be(expected.GetProperty("source").GetString());
    }

    private PriceList Version(JsonElement version)
    {
        var lines = version.GetProperty("lines").EnumerateObject()
            .Select(l => new PriceLine(Id(l.Name), decimal.Parse(l.Value.GetString()!, CultureInfo.InvariantCulture))).ToList();
        var from = DateOnly.Parse(version.GetProperty("effectiveFrom").GetString()!, CultureInfo.InvariantCulture);
        var site = Id("site");
        return PriceList.Create(clock, TenantId.From(Id("company")), FirstDay, new NewPriceList(site, IdOf(version.GetProperty("customer")), "TND", from, lines, "tester")).Value;
    }

    private static Guid? IdOf(JsonElement name) => name.ValueKind == JsonValueKind.Null ? null : Id(name.GetString()!);

    private static Guid Id(string name)
    {
        lock (Ids)
        {
            if (!Ids.TryGetValue(name, out var id))
            {
                id = Guid.NewGuid();
                Ids[name] = id;
            }

            return id;
        }
    }
}
