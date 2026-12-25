using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Sync;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Domain;
using Karry.Testing;
using Npgsql;
using static Karry.Modules.Weighbridge.Tests.WeighbridgeCalls;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>
/// The corrected ticket (US-P3-WB-02 AC2, ADR-0051 §3): an ordinary new ticket with its own number whose record names the
/// original and its reversal; the server takes it only once that reversal is effective, and once per reversal.
/// </summary>
public sealed partial class TicketIssuingTests
{
    [Fact]
    [Trait("Story", "US-P3-WB-02")]
    public async Task A_corrected_ticket_names_the_original_and_its_effective_reversal_once()
    {
        var (quarry, original) = await TicketAsync();
        var reversal = await EffectiveAsync(quarry, original);
        var corrected = Correcting(quarry, original.Number!.Value + 1, original.Id.Value, reversal);

        var ticket = await IssuedAsync(quarry, corrected);

        ticket.Corrects.Should().Be(new TicketCorrection { TicketId = original.Id.Value, ReversalId = reversal });
        (await TicketFlagsAsync(quarry.Tenant)).Should().BeEmpty("the reversed ticket was no trip: the correction is not a quick return (RULE-WB-03)");
        var read = await Json(await host.SendAsync(ApiCall.Get($"/api/v1/weighbridge/tickets/{ticket.Id}") with { Token = quarry.Office.Token }));
        (read.GetProperty("corrects").GetProperty("ticketId").GetGuid(), read.GetProperty("corrects").GetProperty("reversalId").GetGuid())
            .Should().Be((original.Id.Value, reversal));
        (await HandleAsync(quarry, Signed(quarry, Correcting(quarry, original.Number!.Value + 2, original.Id.Value, reversal))))
            .Should().Be(new HandlerOutcome.Rejected(ReversalRules.CorrectionExists.Code, false), "a reversal is corrected once");
    }

    [Fact]
    [Trait("Story", "US-P3-WB-02")]
    public async Task A_ticket_corrects_only_an_effective_reversal_of_that_ticket_at_its_site()
    {
        var (quarry, original) = await TicketAsync();
        var pending = (await RequestedAsync(quarry, original)).GetProperty("id").GetGuid();
        var (_, other) = await TicketAsync();
        var next = original.Number!.Value + 1;
        var site = await host.CreatedAsync(ApiCall.Post("/api/v1/organization/sites", OtherSite()) with { Token = quarry.Office.Token });
        var elsewhere = quarry with { Site = site, Desk = host.Desk(quarry.Tenant, site) };
        var invalid = new HandlerOutcome.Rejected(ReversalRules.CorrectionInvalid.Code, false);

        (await CorrectAsync(quarry, Correcting(quarry, next, original.Id.Value, pending))).Should().Be(invalid, "a pending reversal leaves the original standing");
        (await CorrectAsync(quarry, Correcting(quarry, next, original.Id.Value, Guid.CreateVersion7()))).Should().Be(invalid, "no such reversal");
        await DecideAsync(quarry, await Json(await host.SendAsync(ApiCall.Get($"/api/v1/weighbridge/reversals/{pending}") with { Token = quarry.Office.Token })), "countersign");
        (await CorrectAsync(quarry, Correcting(quarry, next, other.Id.Value, pending))).Should().Be(invalid, "the reversal is of another ticket");
        (await CorrectAsync(elsewhere, Correcting(quarry, next, original.Id.Value, pending))).Should().Be(invalid, "the reversal was made at another site");
        var halfNamed = Correcting(quarry, next, original.Id.Value, pending);
        ((JsonObject)halfNamed["corrects"]!).Remove("reversalId");
        (await CorrectAsync(quarry, halfNamed)).Should().Be(IssueTicket.Invalid, "a correction names both");
        (await CorrectAsync(quarry, Correcting(quarry, next, original.Id.Value, pending))).Should().BeOfType<HandlerOutcome.Accepted>();
    }

    [Fact]
    [Trait("Story", "US-P3-WB-02")]
    public async Task The_database_keeps_a_correction_whole_and_one_per_reversal()
    {
        var (quarry, original) = await TicketAsync();
        var reversal = await EffectiveAsync(quarry, original);
        var ticket = await IssuedAsync(quarry, Correcting(quarry, original.Number!.Value + 1, original.Id.Value, reversal));

        var half = () => host.ExecuteAsync(Copy(ticket, "'corrects_ticket_id', null"));
        var twice = () => host.ExecuteAsync(Copy(ticket, "'provisional_number', 'P-COPY-1'"));

        await half.Should().ThrowAsync<PostgresException>().WithMessage("*ck_scale_tickets_corrects*");
        await twice.Should().ThrowAsync<PostgresException>().WithMessage("*ix_scale_tickets_tenant_id_corrects_reversal_id*");
    }

    /// <summary>An insert of a copy of <paramref name="ticket"/> under new IDs and no final number, with <paramref name="changes"/> (jsonb pairs).</summary>
    private static string Copy(ScaleTicket ticket, string changes) => $"""
        INSERT INTO weighbridge.scale_tickets
        SELECT (jsonb_populate_record(NULL::weighbridge.scale_tickets, to_jsonb(t) || jsonb_build_object(
          'id', gen_random_uuid(), 'envelope_id', gen_random_uuid(), 'number', null, 'provisional_number', 'P-COPY-0', {changes}))).*
        FROM weighbridge.scale_tickets t WHERE id = '{ticket.Id}'
        """;

    /// <summary>A reversal of <paramref name="ticket"/> asked at the desk and countersigned by the controller: its ID.</summary>
    private async Task<Guid> EffectiveAsync(Quarry quarry, ScaleTicket ticket)
    {
        var reversal = await RequestedAsync(quarry, ticket);
        using var decided = await DecideAsync(quarry, reversal, "countersign");
        return reversal.GetProperty("id").GetGuid();
    }

    private Task<HandlerOutcome> CorrectAsync(Quarry desk, JsonObject record) => HandleAsync(desk, Signed(desk, record));

    /// <summary>A new ticket of the quarry, numbered <paramref name="number"/>, correcting <paramref name="original"/> after <paramref name="reversal"/>.</summary>
    private static JsonObject Correcting(Quarry quarry, long number, Guid original, Guid reversal)
    {
        var record = Record(quarry, TicketNumber.Final(number));
        record["corrects"] = new JsonObject { ["ticketId"] = original.ToString(), ["reversalId"] = reversal.ToString() };
        return record;
    }
}
