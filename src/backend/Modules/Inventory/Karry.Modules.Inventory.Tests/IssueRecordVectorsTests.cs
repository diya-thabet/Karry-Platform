using System.Text.Json;
using Karry.Modules.Inventory.Application;
using Karry.Testing;

namespace Karry.Modules.Inventory.Tests;

/// <summary>
/// The issues the store tablet builds (tests/vectors/issue-records.json, the same file as the field app's
/// <c>issueRecord.test.ts</c>), read by the strict reader: one it refuses would be a signed fact lost.
/// </summary>
[Trait("Story", "US-P5-INV-05")]
public sealed class IssueRecordVectorsTests
{
    private static readonly JsonElement Vectors = JsonDocument.Parse(File.ReadAllText(Path.Combine(PostgresServer.RepositoryRoot(), "tests", "vectors", "issue-records.json"))).RootElement;

    public static TheoryData<string> Built => Names("cases");

    public static TheoryData<string> Invalid => Names("invalidRecords");

    [Theory]
    [MemberData(nameof(Built))]
    public void The_server_reads_each_issue_the_tablet_builds(string name)
    {
        var json = Find("cases", name);

        var record = SignedIssueRecord.Read(json);

        record.Should().NotBeNull(name);
        record!.Lines.Select(line => line.Quantity).Should().Equal(json.GetProperty("lines").EnumerateArray().Select(line => line.GetProperty("quantity").GetDecimal()));
    }

    [Theory]
    [MemberData(nameof(Invalid))]
    public void The_server_refuses_each_invalid_issue(string name) => SignedIssueRecord.Read(Find("invalidRecords", name)).Should().BeNull(name);

    private static TheoryData<string> Names(string group) => [.. Vectors.GetProperty(group).EnumerateArray().Select(vector => vector.GetProperty("name").GetString()!)];

    private static JsonElement Find(string group, string name) => Vectors.GetProperty(group).EnumerateArray().Single(vector => vector.GetProperty("name").GetString() == name).GetProperty("record");
}
