using System.Globalization;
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
        var plates = 0;

        // A truck per case: two departures of one truck minutes apart are themselves an anomaly (RULE-WB-03).
        Task<Guid> TruckAsync(decimal tareKg, decimal? payloadKg = null) => CreatedAsync("/api/v1/weighbridge/trucks", quarry.Office,
            new { plate = $"200 TU {++plates}", tare = new { kg = tareKg, on = Today, method = "weighed" }, maxPayloadKg = payloadKg });
        var block = await quarry.ReserveAsync(host, size: 20);
        var planted = new List<string>();

        async Task WeighAsync(long number, Action<JsonObject> change, params string[] rules)
        {
            var record = Record(quarry, TicketNumber.Final(number));
            record["truckId"] = (await TruckAsync(14_250m)).ToString();
            change(record);
            if (record["truckId"]!.GetValue<string>() == "limited")
            {
                record["truckId"] = (await TruckAsync(12_000m, 25_000m)).ToString();
            }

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
            record["truckId"] = "limited";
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

        // One truck gone three times: the late middle ticket makes the last one follow it, five minutes after.
        var shuttle = (await TruckAsync(14_250m)).ToString();
        var left = DateTimeOffset.UtcNow.AddMinutes(-40);

        void LeaveAt(JsonObject record, int minutes)
        {
            record["truckId"] = shuttle;
            record["firstPass"] = Pass(14_250, left.AddMinutes(minutes - 2));
            record["secondPass"] = Pass(40_730, left.AddMinutes(minutes));
        }

        (await SendAsync(HttpMethod.Post, $"/api/v1/sales/customers/{quarry.Customer}/unblock", quarry.Office, new { })).EnsureSuccessStatusCode();
        await WeighAsync(block.First + 7, r => LeaveAt(r, 0));
        var third = Record(quarry, TicketNumber.Final(block.First + 8));
        LeaveAt(third, 30);
        await IssuedAsync(quarry, third);
        await WeighAsync(block.First + 9, r => LeaveAt(r, 25));
        planted.Add($"{third["ticketId"]!.GetValue<string>()} RULE-WB-03");

        (await TicketFlagsAsync(quarry.Tenant)).Should().BeEquivalentTo(planted);

        // US-P3-WB-04 AC2: each rule a ticket broke as it arrived is on its review item too (not the quick return a late
        // ticket found on another one).
        (await ReviewFlagsAsync(quarry.Tenant)).Should().Contain(planted.Where(p => !p.EndsWith("RULE-WB-03", StringComparison.Ordinal)).Distinct());
    }

    [Fact]
    [Trait("Story", "US-P3-WB-04")]
    [Trait("TestCase", "TC-P3-WB-011")]
    public async Task A_ticket_made_while_the_site_is_not_working_is_flagged()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        var now = DateTimeOffset.UtcNow;
        string Clock(int hoursFromNow) => now.AddHours(hoursFromNow).ToString("HH:mm", CultureInfo.InvariantCulture);

        // The site's only shift starts six hours from now (the quarry is on UTC).
        string[] week = ["mon", "tue", "wed", "thu", "fri", "sat", "sun"];
        var shifts = new[] { new { code = "LATER", name = "Plus tard", start = Clock(6), end = Clock(8), days = week } };
        (await SendAsync(HttpMethod.Put, $"/api/v1/organization/sites/{quarry.Site}/shift-patterns/{Today}", quarry.Office, new { shifts })).EnsureSuccessStatusCode();

        var record = Record(quarry, TicketNumber.Final(block.First));
        await IssuedAsync(quarry, record);

        (await TicketFlagsAsync(quarry.Tenant)).Should().Equal($"{record["ticketId"]!.GetValue<string>()} RULE-WB-04");
    }

    [Fact]
    [Trait("Story", "US-P3-WB-04")]
    [Trait("TestCase", "TC-P3-WB-013")]
    public async Task A_countersigned_reversal_flags_the_weighmaster_who_reverses_far_more_than_the_others()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host, size: 10);
        var number = block.First;
        foreach (var other in new[] { Guid.CreateVersion7(), Guid.CreateVersion7() })
        {
            await IssuedAsync(quarry with { Weighmaster = other }, Record(quarry, TicketNumber.Final(number++)));
        }

        var mistaken = new List<ScaleTicket>();
        for (var i = 0; i < 3; i++)
        {
            mistaken.Add(await IssuedAsync(quarry, Record(quarry, TicketNumber.Final(number++))));
        }

        await EffectiveAsync(quarry, mistaken[0]);
        await EffectiveAsync(quarry, mistaken[1]);
        (await SiteFlagsAsync(quarry.Tenant)).Should().BeEmpty("two reversals are under the fewest judged");
        await EffectiveAsync(quarry, mistaken[2]);

        (await SiteFlagsAsync(quarry.Tenant)).Should().Equal($"{quarry.Site} RULE-WB-06 {quarry.Weighmaster}");
    }

    private async Task<IReadOnlyList<string>> ReviewFlagsAsync(Guid tenant)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"SELECT record_id::text || ' ' || flag FROM verification.review_items, jsonb_array_elements_text(flags) AS flag WHERE tenant_id = '{tenant}'", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var flags = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            flags.Add(reader.GetString(0));
        }

        return flags;
    }

    private async Task<IReadOnlyList<string>> SiteFlagsAsync(Guid tenant)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"SELECT subject_id::text || ' ' || rule || ' ' || key FROM integrity.flags WHERE tenant_id = '{tenant}' AND subject_type = 'site' AND closed_at IS NULL", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var flags = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            flags.Add(reader.GetString(0));
        }

        return flags;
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
