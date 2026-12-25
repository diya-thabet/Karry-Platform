using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Contracts;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using static Karry.Modules.Weighbridge.Tests.WeighbridgeCalls;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>
/// The daily close (ADR-0051 §6, P3.6 slice 9): the desk reads its site's day from the server, the weighmaster signs
/// those totals; the close is stored once, only with the server's totals of the moment, and a ticket of the closed day
/// syncing later is kept and flagged <c>AFTER_CLOSE</c> for a controller (TC-P3-WB-022). Each ticket weighs 26 480 kg.
/// </summary>
public sealed partial class TicketIssuingTests
{
    [Fact]
    [Trait("TestCase", "TC-P3-WB-022")]
    public async Task A_day_is_closed_once_with_the_servers_totals_and_a_later_ticket_of_that_day_is_kept_flagged_after_close()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        var first = await IssuedAsync(quarry, Record(quarry, TicketNumber.Final(block.First)));
        await IssuedAsync(quarry, Record(quarry, TicketNumber.Final(block.First + 1)));
        var day = DayOf(first);

        var read = await DayAsync(quarry, day);
        var totals = read.GetProperty("totals");
        (totals.GetProperty("tickets").GetInt32(), totals.GetProperty("netKg").GetInt64(), totals.GetProperty("reversed").GetInt32()).Should().Be((2, 52_960L, 0));
        totals.GetProperty("customers").EnumerateArray().Single().GetProperty("id").GetGuid().Should().Be(quarry.Customer);
        read.GetProperty("close").ValueKind.Should().Be(JsonValueKind.Null);

        var close = CloseRecord(day, read);
        (await HandleAsync(quarry, Signed(quarry, close, DailyCloseRecord.Type, "closeId"), CloseDay.Name)).Should().BeOfType<HandlerOutcome.Accepted>();
        var portal = await Json(await host.SendAsync(ApiCall.Get(PortalClose(quarry.Site, day)) with { Token = quarry.Office.Token }));
        portal.GetProperty("close").GetProperty("totals").GetProperty("netKg").GetInt64().Should().Be(52_960, "the portal reads the day's close");
        (await Json(await host.SendAsync(ApiCall.Get(PortalClose(quarry.Site, day.AddDays(-1))) with { Token = quarry.Office.Token }))).GetProperty("close").ValueKind.Should().Be(JsonValueKind.Null);
        (await DayAsync(quarry, day)).GetProperty("close").GetProperty("totalsHash").GetString().Should().Be(read.GetProperty("totalsHash").GetString());
        (await host.ScalarAsync<string>($"SELECT string_agg(event_type, ',') FROM audit.ledger_entries WHERE tenant_id = '{quarry.Tenant}' AND event_type LIKE 'weighbridge.day%'"))
            .Should().Be("weighbridge.day_closed.v1");
        (await HandleAsync(quarry, Signed(quarry, CloseRecord(day, read), DailyCloseRecord.Type, "closeId"), CloseDay.Name))
            .Should().Be(new HandlerOutcome.Rejected(DailyCloseRules.DayClosed.Code, false), "a site's day is closed at most once");

        var late = Record(quarry, TicketNumber.Final(block.First + 2));
        var outcome = await HandleAsync(quarry, Signed(quarry, late));

        var lateId = late["ticketId"]!.GetValue<string>();
        outcome.Should().BeEquivalentTo(new HandlerOutcome.Conflict(Guid.Parse(lateId), [TicketFlags.AfterClose]), "a signed sale is never lost");
        (await host.ScalarAsync<string>($"SELECT flags::text FROM verification.review_items WHERE record_id = '{lateId}'")).Should().Contain(TicketFlags.AfterClose);
        (await DayAsync(quarry, day)).GetProperty("close").GetProperty("totals").GetProperty("tickets").GetInt32().Should().Be(2, "the close keeps what was signed");
        var facts = await CloseFactsAsync(quarry, Guid.Parse(close["closeId"]!.GetValue<string>()));
        (facts!.Tickets, facts.NetKg, facts.AfterClose, facts.Day).Should().Be((2, 52_960L, 1, day), "the late ticket is listed beside the close, never in it");
    }

    /// <summary>The close as Documents reads it, in the quarry's company.</summary>
    private async Task<DayCloseFacts?> CloseFactsAsync(Quarry quarry, Guid closeId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(quarry.Tenant));
        return await scope.ServiceProvider.GetRequiredService<IDayCloseFacts>().FindAsync(closeId, Ct);
    }

    [Fact]
    [Trait("TestCase", "TC-P3-WB-022")]
    public async Task A_close_is_refused_when_the_days_tickets_changed_since_they_were_read_before_the_day_or_with_totals_not_hashed()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        var day = DayOf(await IssuedAsync(quarry, Record(quarry, TicketNumber.Final(block.First))));
        var read = await DayAsync(quarry, day);
        await IssuedAsync(quarry, Record(quarry, TicketNumber.Final(block.First + 1)));
        var tomorrow = day.AddDays(1);
        var tampered = CloseRecord(day, read);
        tampered["totals"]!["netKg"] = 1;

        var outcomes = new List<HandlerOutcome>();
        foreach (var record in new[] { CloseRecord(day, read), CloseRecord(tomorrow, await DayAsync(quarry, tomorrow)), tampered })
        {
            outcomes.Add(await HandleAsync(quarry, Signed(quarry, record, DailyCloseRecord.Type, "closeId"), CloseDay.Name));
        }

        outcomes.Should().Equal(
            new HandlerOutcome.Rejected(DailyCloseRules.TotalsChanged.Code, false),
            new HandlerOutcome.Rejected(DailyCloseRules.DayNotOver.Code, false),
            CloseDay.Invalid);
        (await DayAsync(quarry, day)).GetProperty("close").ValueKind.Should().Be(JsonValueKind.Null);
    }

    private static string PortalClose(Guid site, DateOnly day) =>
        $"/api/v1/weighbridge/daily-closes?siteId={site}&day={day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

    /// <summary>The site's day of a ticket's second pass (the test sites keep UTC).</summary>
    private static DateOnly DayOf(ScaleTicket ticket) => DateOnly.FromDateTime(ticket.SecondPass.At.UtcDateTime);

    private static async Task<JsonElement> DayAsync(Quarry quarry, DateOnly day)
    {
        var response = await quarry.Desk.SendAsync(HttpMethod.Get, $"/api/v1/weighbridge/desk/day?day={day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await Json(response);
    }

    /// <summary>A close of <paramref name="day"/> signing the totals and hash the desk read.</summary>
    private static JsonObject CloseRecord(DateOnly day, JsonElement read) => new()
    {
        ["closeId"] = Guid.CreateVersion7().ToString(),
        ["day"] = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["totals"] = JsonNode.Parse(read.GetProperty("totals").GetRawText()),
        ["totalsHash"] = read.GetProperty("totalsHash").GetString(),
    };
}
