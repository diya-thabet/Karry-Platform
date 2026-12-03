using System.Text.Json;
using Karry.Modules.Weighbridge.Application;
using Karry.Testing;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>
/// The records of <c>tests/vectors/ticket-reversal-record.json</c>, the ones the desk's <c>reverseTicket.test.ts</c>
/// builds, are what the server's strict <see cref="ReversalRecord"/> reader accepts (ADR-0051 §1).
/// </summary>
[Trait("Story", "US-P3-WB-02")]
public sealed class ReversalRecordVectorsTests
{
    private static readonly JsonElement Cases =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(PostgresServer.RepositoryRoot(), "tests", "vectors", "ticket-reversal-record.json"))).RootElement.GetProperty("cases");

    public static TheoryData<string> Names() => [.. Cases.EnumerateArray().Select(c => c.GetProperty("name").GetString()!)];

    [Theory]
    [MemberData(nameof(Names))]
    public void The_server_reads_the_reversal_the_desk_signs(string name)
    {
        var json = Cases.EnumerateArray().Single(c => c.GetProperty("name").GetString() == name).GetProperty("record");

        var record = ReversalRecord.Read(json);

        record.Should().Be(new ReversalRecord
        {
            ReversalId = json.GetProperty("reversalId").GetGuid(),
            TicketId = json.GetProperty("ticketId").GetGuid(),
            Reason = json.GetProperty("reason").GetString()!,
        });
    }

    [Fact]
    public void A_record_with_another_member_or_without_its_reason_is_not_read()
    {
        using var extra = JsonDocument.Parse("""{"reversalId":"0197abcd-0000-7000-8000-00000000e001","ticketId":"0197abcd-0000-7000-8000-00000000f001","reason":"x","number":1}""");
        using var missing = JsonDocument.Parse("""{"reversalId":"0197abcd-0000-7000-8000-00000000e001","ticketId":"0197abcd-0000-7000-8000-00000000f001"}""");

        (ReversalRecord.Read(extra.RootElement), ReversalRecord.Read(missing.RootElement)).Should().Be((null, null));
    }
}
