using System.Text.Json;
using Karry.Modules.Weighbridge.Domain;
using Karry.Testing;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>
/// The server's ticket rules give exactly the answers of <c>tests/vectors/scale-ticket-rules.json</c>, the file the
/// weighbridge desk's tests read too (<c>passTwoRules.test.ts</c>), so the desk never blocks what the server accepts
/// unflagged, nor signs what it refuses (ADR-0045 §8): the net, the error and the flags of each case.
/// </summary>
[Trait("Story", "US-P3-WB-01")]
public sealed class TicketRuleVectorsTests
{
    private static readonly DateTimeOffset Morning = new(2026, 12, 2, 7, 0, 0, TimeSpan.Zero);

    private static readonly JsonElement Cases =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(PostgresServer.RepositoryRoot(), "tests", "vectors", "scale-ticket-rules.json"))).RootElement.GetProperty("cases");

    public static TheoryData<string> Names() => [.. Cases.EnumerateArray().Select(c => c.GetProperty("name").GetString()!)];

    [Theory]
    [MemberData(nameof(Names))]
    public void The_server_answers_each_case_as_the_vectors_say(string name)
    {
        var vector = Cases.EnumerateArray().Single(c => c.GetProperty("name").GetString() == name);
        var weighing = new TicketWeighing(Direction(vector), PassOf(vector.GetProperty("first"), 0), PassOf(vector.GetProperty("second"), 20));
        var context = ContextOf(vector);
        var expected = vector.GetProperty("expect");

        var net = TicketRules.Net(weighing, context);
        var error = net.IsSuccess ? TicketRules.CustomerProblem(context) : net.Error;

        error?.Code.Should().Be(expected.GetProperty("error").GetString());
        if (error is null)
        {
            expected.GetProperty("error").ValueKind.Should().Be(JsonValueKind.Null);
        }

        if (expected.GetProperty("net").ValueKind == JsonValueKind.Number)
        {
            net.Value.Should().Be(expected.GetProperty("net").GetDecimal());
        }

        TicketRules.Flags(weighing, context).Should().Equal(expected.GetProperty("flags").EnumerateArray().Select(f => f.GetString()));
    }

    private static TicketDirection Direction(JsonElement vector) =>
        vector.GetProperty("direction").GetString() == "inbound" ? TicketDirection.Inbound : TicketDirection.Outbound;

    private static Pass PassOf(JsonElement pass, int minutes)
    {
        var manual = pass.GetProperty("source").GetString() == "manual";
        return new Pass(pass.GetProperty("kg").GetDecimal(), Morning.AddMinutes(minutes), manual ? WeightSource.Manual : WeightSource.StoredTare,
            manual ? new string('a', 64) : null);
    }

    private static IssueContext ContextOf(JsonElement vector) => new()
    {
        StoredTareAllowed = vector.TryGetProperty("storedTareAllowed", out var allowed) && allowed.GetBoolean(),
        CustomerBlocked = vector.TryGetProperty("customerBlocked", out var blocked) && blocked.GetBoolean(),
        Override = vector.TryGetProperty("override", out var given)
            ? new CustomerOverride(given.GetProperty("by").GetString()!, given.GetProperty("reason").GetString()!)
            : null,
    };
}
