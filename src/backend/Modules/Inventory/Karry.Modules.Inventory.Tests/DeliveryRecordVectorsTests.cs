using System.Text.Json;
using Karry.Modules.Inventory.Application;
using Karry.Testing;

namespace Karry.Modules.Inventory.Tests;

/// <summary>
/// The goods the store tablet signs for (tests/vectors/delivery-records.json, the same file as the field app's
/// <c>goodsRecord.test.ts</c>), read by the strict reader: one it refuses would be a signed fact lost.
/// </summary>
[Trait("Story", "US-P5-INV-04")]
public sealed class DeliveryRecordVectorsTests
{
    private static readonly JsonElement Vectors = JsonDocument.Parse(File.ReadAllText(Path.Combine(PostgresServer.RepositoryRoot(), "tests", "vectors", "delivery-records.json"))).RootElement;

    public static TheoryData<string> Built => Names("cases");

    public static TheoryData<string> Invalid => Names("invalidRecords");

    [Theory]
    [MemberData(nameof(Built))]
    public void The_server_reads_each_delivery_the_tablet_builds(string name)
    {
        var json = Find("cases", name);

        var record = SignedDeliveryRecord.Read(json);

        record.Should().NotBeNull(name);
        record!.Lines.Select(line => line.Quantity).Should().Equal(json.GetProperty("lines").EnumerateArray().Select(line => line.GetProperty("quantity").GetDecimal()));
    }

    [Theory]
    [MemberData(nameof(Invalid))]
    public void The_server_refuses_each_invalid_delivery(string name) => SignedDeliveryRecord.Read(Find("invalidRecords", name)).Should().BeNull(name);

    private static TheoryData<string> Names(string group) => [.. Vectors.GetProperty(group).EnumerateArray().Select(vector => vector.GetProperty("name").GetString()!)];

    private static JsonElement Find(string group, string name) => Vectors.GetProperty(group).EnumerateArray().Single(vector => vector.GetProperty("name").GetString() == name).GetProperty("record");
}
