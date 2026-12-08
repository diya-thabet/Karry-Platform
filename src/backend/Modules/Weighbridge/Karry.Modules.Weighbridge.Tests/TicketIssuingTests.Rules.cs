using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Weighbridge.Domain;
using Npgsql;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>The weighbridge rules on arriving tickets (US-P3-WB-04): a day with planted anomalies gives exactly their flags.</summary>
public sealed partial class TicketIssuingTests
{
    [Fact]
    [Trait("Story", "US-P3-WB-04")]
    public async Task A_day_of_tickets_raises_exactly_the_planted_flags()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var limited = await CreatedAsync("/api/v1/weighbridge/trucks", quarry.Office,
            new { plate = "200 TU 25", tare = new { kg = 12_000m, on = Today, method = "weighed" }, maxPayloadKg = 25_000m });
        var block = await quarry.ReserveAsync(host, size: 10);
        var planted = new List<string>();

        async Task WeighAsync(long number, Action<JsonObject> change, params string[] rules)
        {
            var record = Record(quarry, TicketNumber.Final(number));
            change(record);
            var signed = Signed(quarry, record);
            if (rules.Contains("RULE-WB-05"))
            {
                signed.Remove("captures");
            }

            (await HandleAsync(quarry, signed)).Should().NotBeOfType<HandlerOutcome.Rejected>();
            planted.AddRange(rules.Select(rule => $"{record["ticketId"]!.GetValue<string>()} {rule}"));
        }

        void Load(JsonObject record, long first, long second)
        {
            record["truckId"] = limited.ToString();
            record["firstPass"]!["kg"] = first;
            record["secondPass"]!["kg"] = second;
        }

        await WeighAsync(block.First, _ => { });
        await WeighAsync(block.First + 1, r => r["firstPass"]!["kg"] = 14_678, "RULE-WB-01");
        await WeighAsync(block.First + 2, r => Load(r, 12_000, 37_000));
        await WeighAsync(block.First + 3, r => Load(r, 12_000, 37_001), "RULE-WB-02");
        await WeighAsync(
            block.First + 4,
            r =>
            {
                r["direction"] = "inbound";
                Load(r, 40_000, 12_500);
            },
            "RULE-WB-01",
            "RULE-WB-02");

        // A photo from elsewhere than the desk's camera, then a blocked customer served on an override.
        await WeighAsync(block.First + 5, _ => { }, "RULE-WB-05", "RULE-WB-05");
        (await SendAsync(HttpMethod.Post, $"/api/v1/sales/customers/{quarry.Customer}/block", quarry.Office, new { reason = "Impayés" })).EnsureSuccessStatusCode();
        await WeighAsync(block.First + 6, r => r["override"] = new JsonObject { ["by"] = "site-manager-1", ["reason"] = "Paid in cash" }, "RULE-WB-07");

        (await TicketFlagsAsync(quarry.Tenant)).Should().BeEquivalentTo(planted);
    }

    private async Task<IReadOnlyList<string>> TicketFlagsAsync(Guid tenant)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"SELECT subject_id::text || ' ' || rule FROM integrity.flags WHERE tenant_id = '{tenant}' AND subject_type = 'scale_ticket' AND closed_at IS NULL", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var flags = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            flags.Add(reader.GetString(0));
        }

        return flags;
    }
}
