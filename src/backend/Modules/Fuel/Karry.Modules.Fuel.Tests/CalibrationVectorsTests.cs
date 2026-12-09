using System.Globalization;
using System.Text.Json;
using Karry.Modules.Fuel.Domain;
using Karry.Testing;

namespace Karry.Modules.Fuel.Tests;

/// <summary>
/// The same vectors as <c>@karry/offline</c>'s <c>litresAt</c> (tests/vectors/fuel-litres.json): the tablet's estimate of a
/// dip in litres is exact, rounded to 0.01 L half to even, as the server reads it (ADR-0046 §2).
/// </summary>
[Trait("Story", "US-P3-FUEL-01")]
public sealed class CalibrationVectorsTests
{
    private static readonly JsonElement Vectors = JsonDocument.Parse(File.ReadAllText(Path.Combine(PostgresServer.RepositoryRoot(), "tests", "vectors", "fuel-litres.json"))).RootElement;

    public static TheoryData<int> Dips => [.. Vectors.GetProperty("cases").EnumerateArray().Select(c => c.GetProperty("dipMm").GetInt32())];

    [Theory]
    [MemberData(nameof(Dips))]
    public void The_server_reads_each_dip_as_the_vectors_say(int dipMm)
    {
        var points = Vectors.GetProperty("table").EnumerateArray()
            .Select(p => new CalibrationPoint(Number(p[0]), Number(p[1])));
        var table = CalibrationTable.From([.. points]).Value;
        var expected = Vectors.GetProperty("cases").EnumerateArray().Single(c => c.GetProperty("dipMm").GetInt32() == dipMm).GetProperty("litres");

        var read = table.LitresAt(dipMm / 10m);

        if (expected.ValueKind == JsonValueKind.Null)
        {
            read.IsSuccess.Should().BeFalse();
        }
        else
        {
            read.Value.Should().Be(Number(expected));
        }
    }

    private static decimal Number(JsonElement text) => decimal.Parse(text.GetString()!, NumberStyles.Number, CultureInfo.InvariantCulture);
}
