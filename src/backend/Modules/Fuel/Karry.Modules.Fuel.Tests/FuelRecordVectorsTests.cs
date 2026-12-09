using System.Text.Json;
using Karry.Modules.Fuel.Application;
using Karry.Testing;

namespace Karry.Modules.Fuel.Tests;

/// <summary>
/// The fuel records the tablet builds (tests/vectors/fuel-records.json, the same file as the field app's
/// <c>fuelRecords.test.ts</c>): the strict readers take every record the tablet builds, and refuse the invalid ones.
/// A record the tablet signs and the server refuses for good is a lost fact, so the two sides must agree member for member.
/// </summary>
[Trait("Story", "US-P3-FUEL-02")]
public sealed class FuelRecordVectorsTests
{
    private static readonly JsonElement Vectors = JsonDocument.Parse(File.ReadAllText(Path.Combine(PostgresServer.RepositoryRoot(), "tests", "vectors", "fuel-records.json"))).RootElement;

    private static readonly Dictionary<string, Func<JsonElement, object?>> Readers = new()
    {
        ["dip"] = DipRecord.Read,
        ["delivery"] = DeliveryRecord.Read,
        ["dispense"] = DispenseRecord.Read,
        ["otherUse"] = OtherUseRecord.Read,
    };

    public static TheoryData<string> Built => Names("cases");

    public static TheoryData<string> Invalid => Names("invalidRecords");

    [Theory]
    [MemberData(nameof(Built))]
    public void The_server_reads_each_record_the_tablet_builds(string name)
    {
        var vector = Find("cases", name);

        Readers[vector.GetProperty("kind").GetString()!](vector.GetProperty("record")).Should().NotBeNull(name);
    }

    [Theory]
    [MemberData(nameof(Invalid))]
    public void The_server_refuses_each_invalid_record(string name)
    {
        var vector = Find("invalidRecords", name);

        Readers[vector.GetProperty("kind").GetString()!](vector.GetProperty("record")).Should().BeNull(name);
    }

    private static TheoryData<string> Names(string group) => [.. Vectors.GetProperty(group).EnumerateArray().Select(v => v.GetProperty("name").GetString()!)];

    private static JsonElement Find(string group, string name) => Vectors.GetProperty(group).EnumerateArray().Single(v => v.GetProperty("name").GetString() == name);
}
