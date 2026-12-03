using System.Text.Json;
using Karry.Modules.Weighbridge.Application;
using Karry.Testing;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>
/// The records of <c>tests/vectors/scale-ticket-record.json</c>, the ones the weighbridge desk's <c>signTicket.test.ts</c>
/// builds, are what the server's strict <see cref="TicketRecord"/> reader accepts (ADR-0045 §12): a desk never signs a
/// record the server refuses for its shape.
/// </summary>
[Trait("Story", "US-P3-WB-01")]
public sealed class TicketRecordVectorsTests
{
    private static readonly JsonElement Cases =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(PostgresServer.RepositoryRoot(), "tests", "vectors", "scale-ticket-record.json"))).RootElement.GetProperty("cases");

    public static TheoryData<string> Names() => [.. Cases.EnumerateArray().Select(c => c.GetProperty("name").GetString()!)];

    [Theory]
    [MemberData(nameof(Names))]
    public void The_server_reads_the_record_the_desk_signs(string name)
    {
        var vector = Cases.EnumerateArray().Single(c => c.GetProperty("name").GetString() == name);
        var json = vector.GetProperty("record");

        var record = TicketRecord.Read(json);

        record.Should().NotBeNull();
        record!.TicketId.Should().Be(json.GetProperty("ticketId").GetGuid());
        record.FirstPass.Kg.Should().Be(json.GetProperty("firstPass").GetProperty("kg").GetInt64());
        record.SecondPass.Photo.Should().Be(json.GetProperty("secondPass").GetProperty("photo").GetString());
        (record.Number, record.ProvisionalNumber).Should().Be((Optional(json, "number")?.GetInt64(), Optional(json, "provisionalNumber")?.GetString()));
        record.Override?.By.Should().Be(Optional(json, "override")?.GetProperty("by").GetString());
        record.CustomerSignature.Should().Be(Optional(json, "customerSignature")?.GetString());
        record.OrderId.Should().Be(Optional(json, "orderId")?.GetGuid());
    }

    private static JsonElement? Optional(JsonElement json, string member) => json.TryGetProperty(member, out var value) ? value : null;
}
