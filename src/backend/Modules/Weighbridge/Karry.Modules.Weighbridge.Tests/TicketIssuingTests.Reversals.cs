using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Sync;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Weighbridge.Application;
using Karry.Modules.Weighbridge.Contracts;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Karry.Modules.Weighbridge.Tests.WeighbridgeCalls;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>
/// Reversing a ticket (US-P3-WB-02, ADR-0051 §1–§3): the weighmaster signs the request at the desk
/// (<c>weighbridge.ticket.reverse.v1</c>); it is pending and changes nothing until a controller countersigns it in the
/// portal, after a recent sign-in and never as one of the weighmasters involved (four eyes).
/// </summary>
public sealed partial class TicketIssuingTests
{
    [Fact]
    [Trait("Story", "US-P3-WB-02")]
    [Trait("TestCase", "TC-P3-WB-005")]
    public async Task A_reversal_is_pending_until_a_controller_countersigns_it_and_is_decided_once()
    {
        var (quarry, ticket) = await TicketAsync();
        var reversal = Reversing(ticket, "Wrong product");

        var outcome = await HandleAsync(quarry, Signed(quarry, reversal, ReversalRecord.Type, "reversalId"), ReverseTicket.Name);

        var id = Guid.Parse(reversal["reversalId"]!.GetValue<string>());
        outcome.Should().Be(new HandlerOutcome.Accepted(id));
        var pending = await Json(await host.SendAsync(ApiCall.Get($"/api/v1/weighbridge/reversals/{id}") with { Token = quarry.Office.Token }));
        (pending.GetProperty("status").GetString(), pending.GetProperty("ticketId").GetGuid(), pending.GetProperty("reason").GetString())
            .Should().Be(("pending", ticket.Id.Value, "Wrong product"));
        ReversalRules.Counted(ticket, ReversalStatus.Pending).NetKg.Should().Be(26_480m, "a pending reversal changes nothing");

        using var countersigned = await DecideAsync(quarry, pending, "countersign");
        countersigned.StatusCode.Should().Be(HttpStatusCode.OK, await countersigned.Content.ReadAsStringAsync(Ct));
        var effective = await Json(countersigned);
        (effective.GetProperty("status").GetString(), effective.GetProperty("decidedBy").GetString()).Should().Be(("effective", WeighbridgeHost.Controller));
        ReversalRules.Counted(ticket, ReversalStatus.Effective).Should().Be(new CountedQuantity { NetKg = 0m, Amount = 0m });

        using var again = await DecideAsync(quarry, effective, "decline", new { reason = "Changed my mind" });
        (again.StatusCode, await CodeAsync(again)).Should().Be((HttpStatusCode.Conflict, ReversalRules.Decided.Code));
        (await Json(await host.SendAsync(ApiCall.Get($"/api/v1/weighbridge/reversals?ticketId={ticket.Id}&status=effective") with { Token = quarry.Office.Token })))
            .GetProperty("items").GetArrayLength().Should().Be(1);
        (await LedgerAsync(quarry.Tenant)).Should().Be(
            "weighbridge.ticket_issued.v1,weighbridge.ticket_reversal_requested.v1,weighbridge.ticket_reversal_decided.v1");
        (await HandleAsync(quarry, Signed(quarry, Reversing(ticket, "Again"), ReversalRecord.Type, "reversalId"), ReverseTicket.Name))
            .Should().Be(ReverseTicket.AlreadyReversed, "an effective reversal is the ticket's last");
    }

    [Fact]
    [Trait("Story", "US-P3-INT-01")]
    public async Task The_weighmaster_ranking_counts_each_ones_tickets_and_reversed_ones_in_the_period()
    {
        var (quarry, ticket) = await TicketAsync();
        var reversal = await RequestedAsync(quarry, ticket);
        using var countersigned = await DecideAsync(quarry, reversal, "countersign");

        var now = await RankedAsync(quarry.Tenant, DateTimeOffset.UtcNow.AddYears(-5));
        var later = await RankedAsync(quarry.Tenant, DateTimeOffset.UtcNow.AddDays(1));

        countersigned.StatusCode.Should().Be(HttpStatusCode.OK);
        now.Rows.Select(r => (Guid.Parse(r.Key), r.Total, r.Flagged)).Should().Equal((quarry.Weighmaster, 1, 1));
        later.Rows.Should().BeEmpty("tickets weighed before the period are not counted");
    }

    private async Task<Leaderboard> RankedAsync(Guid tenant, DateTimeOffset since)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        var period = new DashboardScope { Now = DateTimeOffset.UtcNow, Since = since };
        foreach (var board in scope.ServiceProvider.GetServices<ILeaderboards>())
        {
            var ranked = await board.RankAsync(period, Ct);
            if (ranked.Board == Leaderboard.Weighmasters)
            {
                return ranked;
            }
        }

        throw new InvalidOperationException("No weighmaster ranking is registered.");
    }

    [Fact]
    [Trait("Story", "US-P3-WB-02")]
    [Trait("TestCase", "TC-P3-WB-021")]
    public async Task Neither_weighmaster_involved_decides_on_a_reversal()
    {
        var (quarry, ticket) = await TicketAsync();
        var desk = quarry with { Weighmaster = Guid.CreateVersion7() };
        var reversal = await RequestedAsync(desk, ticket);

        foreach (var signer in new[] { desk.Weighmaster, quarry.Weighmaster })
        {
            host.FieldAccountOf[WeighbridgeHost.Controller] = signer;
            using var refused = await DecideAsync(quarry, reversal, "countersign");
            (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, ReversalRules.OwnReversal.Code));
        }

        host.FieldAccountOf[WeighbridgeHost.Controller] = Guid.CreateVersion7();
        using var decided = await DecideAsync(quarry, reversal, "countersign");
        decided.StatusCode.Should().Be(HttpStatusCode.OK, "another person decides");
        host.FieldAccountOf.TryRemove(WeighbridgeHost.Controller, out _);
    }

    [Fact]
    [Trait("Story", "US-P3-WB-02")]
    public async Task A_declined_reversal_leaves_the_ticket_standing_and_reversible_again()
    {
        var (quarry, ticket) = await TicketAsync();
        var reversal = await RequestedAsync(quarry, ticket);

        using var noReason = await DecideAsync(quarry, reversal, "decline", new { reason = " " });
        (noReason.StatusCode, await CodeAsync(noReason)).Should().Be((HttpStatusCode.BadRequest, ReversalRules.ReasonInvalid.Code));
        using var declined = await DecideAsync(quarry, reversal, "decline", new { reason = "The ticket is right" });
        var read = await Json(declined);
        (read.GetProperty("status").GetString(), read.GetProperty("declineReason").GetString()).Should().Be(("declined", "The ticket is right"));
        ReversalRules.Counted(ticket, ReversalStatus.Declined).NetKg.Should().Be(26_480m);

        (await HandleAsync(quarry, Signed(quarry, Reversing(ticket, "Really wrong"), ReversalRecord.Type, "reversalId"), ReverseTicket.Name))
            .Should().BeOfType<HandlerOutcome.Accepted>();
    }

    [Fact]
    [Trait("Story", "US-P3-WB-02")]
    public async Task The_desk_reverses_only_a_known_ticket_of_its_site_once_at_a_time_and_with_a_reason()
    {
        var (quarry, ticket) = await TicketAsync();
        var other = await host.CreatedAsync(ApiCall.Post("/api/v1/organization/sites", OtherSite()) with { Token = quarry.Office.Token });
        var elsewhere = quarry with { Site = other, Desk = host.Desk(quarry.Tenant, other) };
        var unknown = Reversing(ticket, "Wrong product");
        unknown["ticketId"] = Guid.CreateVersion7().ToString();
        var first = Signed(quarry, Reversing(ticket, "Wrong product"), ReversalRecord.Type, "reversalId");

        (await ReverseAsync(quarry, Reversing(ticket, " "))).Should().Be(new HandlerOutcome.Rejected(ReversalRules.ReasonInvalid.Code, false));
        (await ReverseAsync(quarry, unknown)).Should().Be(ReverseTicket.TicketUnknown);
        (await ReverseAsync(elsewhere, Reversing(ticket, "Wrong product"))).Should().Be(new HandlerOutcome.Rejected(ReversalRules.OtherSite.Code, false));
        var accepted = await HandleAsync(quarry, first, ReverseTicket.Name);
        (await HandleAsync(quarry, first, ReverseTicket.Name)).Should().Be(accepted, "the same signed request sent again stores nothing new");
        (await ReverseAsync(quarry, Reversing(ticket, "Twice"))).Should().Be(ReverseTicket.AlreadyReversed);
        var extra = Reversing(ticket, "Wrong product");
        extra["number"] = 3;
        (await ReverseAsync(quarry, extra)).Should().Be(ReverseTicket.Invalid, "the record has exactly its members");
    }

    [Fact]
    [Trait("Story", "US-P3-WB-02")]
    public async Task A_decision_needs_the_permission_a_recent_sign_in_the_site_and_the_version_read()
    {
        var (quarry, ticket) = await TicketAsync();
        var reversal = await RequestedAsync(quarry, ticket);
        var stranger = await QuarryAsync(Basis.Tonnes);

        using var stale = await DecideAsync(quarry, reversal, new Decision { Action = "countersign", IfMatch = "\"1\"" });
        using var notRecent = await DecideAsync(quarry, reversal, new Decision { Action = "countersign", Recent = false });
        using var weighmaster = await DecideAsync(quarry, reversal, new Decision { Action = "countersign", Subject = WeighbridgeHost.Weighmaster });
        using var otherCompany = await DecideAsync(stranger, reversal, "countersign");

        new[] { (stale.StatusCode, await CodeAsync(stale)), (notRecent.StatusCode, await CodeAsync(notRecent)), (weighmaster.StatusCode, await CodeAsync(weighmaster)), (otherCompany.StatusCode, await CodeAsync(otherCompany)) }
            .Should().Equal(
                (HttpStatusCode.Conflict, "request.version_conflict"),
                (HttpStatusCode.Unauthorized, PermissionMiddleware.StepUpCode),
                (HttpStatusCode.Forbidden, PermissionMiddleware.ForbiddenCode),
                (HttpStatusCode.NotFound, ReversalDecisions.NotFound.Code));
        (await host.SendAsync(ApiCall.Get("/api/v1/weighbridge/reversals?status=later") with { Token = quarry.Office.Token })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    [Trait("Story", "US-P3-WB-02")]
    public async Task What_the_desk_signed_never_changes_and_a_reversal_is_never_deleted()
    {
        var (quarry, ticket) = await TicketAsync();
        var reversal = await RequestedAsync(quarry, ticket);
        var id = reversal.GetProperty("id").GetGuid();

        var changeReason = () => host.ExecuteAsync($"UPDATE weighbridge.ticket_reversals SET reason = 'Edited' WHERE id = '{id}'");
        var delete = () => host.ExecuteAsync($"DELETE FROM weighbridge.ticket_reversals WHERE id = '{id}'");

        await changeReason.Should().ThrowAsync<PostgresException>().WithMessage("*only the decision*");
        await delete.Should().ThrowAsync<PostgresException>().WithMessage("*never deleted*");
        (await DecideAsync(quarry, reversal, "countersign")).StatusCode.Should().Be(HttpStatusCode.OK);
        var undo = () => host.ExecuteAsync($"UPDATE weighbridge.ticket_reversals SET status = 'Pending', decided_at = NULL WHERE id = '{id}'");
        await undo.Should().ThrowAsync<PostgresException>().WithMessage("*decided once*");
    }

    [Fact]
    [Trait("Story", "US-P3-WB-02")]
    public async Task Other_modules_read_whether_a_ticket_is_reversed_and_whether_its_customer_signed()
    {
        var (quarry, ticket) = await TicketAsync();
        var declined = await RequestedAsync(quarry, ticket);
        (await DecideAsync(quarry, declined, "decline", new { reason = "The ticket is right" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var afterDecline = await FactsAsync(quarry, ticket);
        var reversal = await RequestedAsync(quarry, ticket);
        var pending = await FactsAsync(quarry, ticket);
        (await DecideAsync(quarry, reversal, "countersign")).StatusCode.Should().Be(HttpStatusCode.OK);

        (afterDecline?.Reversal, pending?.Reversal, (await FactsAsync(quarry, ticket))?.Reversal).Should().Be((null, "pending", "effective"));
        afterDecline?.CustomerSigned.Should().BeFalse("nobody signed this ticket but the weighmaster");
    }

    private async Task<TicketFacts?> FactsAsync(Quarry quarry, ScaleTicket ticket)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(quarry.Tenant));
        return await scope.ServiceProvider.GetRequiredService<ITicketFacts>().FindAsync(ticket.Id.Value, Ct);
    }

    /// <summary>A company with one ticket issued at its desk.</summary>
    private async Task<(Quarry Quarry, ScaleTicket Ticket)> TicketAsync()
    {
        var quarry = await QuarryAsync(Basis.Tonnes);
        var block = await quarry.ReserveAsync(host);
        return (quarry, await IssuedAsync(quarry, Record(quarry, TicketNumber.Final(block.First))));
    }

    /// <summary>A reversal of <paramref name="ticket"/> signed at <paramref name="desk"/>, as the portal reads it.</summary>
    private async Task<JsonElement> RequestedAsync(Quarry desk, ScaleTicket ticket)
    {
        var record = Reversing(ticket, "Wrong customer");
        (await ReverseAsync(desk, record)).Should().BeOfType<HandlerOutcome.Accepted>();
        return await Json(await host.SendAsync(ApiCall.Get($"/api/v1/weighbridge/reversals/{record["reversalId"]}") with { Token = desk.Office.Token }));
    }

    private Task<HandlerOutcome> ReverseAsync(Quarry desk, JsonObject record) =>
        HandleAsync(desk, Signed(desk, record, ReversalRecord.Type, "reversalId"), ReverseTicket.Name);

    private static JsonObject Reversing(ScaleTicket ticket, string reason) => new()
    {
        ["reversalId"] = Guid.CreateVersion7().ToString(),
        ["ticketId"] = ticket.Id.Value.ToString(),
        ["reason"] = reason,
    };

    /// <summary>A decision as the portal sends it: by the controller of the quarry's company, signed in just now, on the version read.</summary>
    private Task<HttpResponseMessage> DecideAsync(Quarry quarry, JsonElement reversal, string action, object? body = null) =>
        DecideAsync(quarry, reversal, new Decision { Action = action, Body = body });

    private async Task<HttpResponseMessage> DecideAsync(Quarry quarry, JsonElement reversal, Decision decision)
    {
        var claims = new List<(string, string)>(TestTokens.SecondFactor) { (TenantResolutionMiddleware.TenantClaim, quarry.Tenant.ToString()) };
        if (decision.Recent)
        {
            claims.Add((PermissionMiddleware.AuthTimeClaim, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/weighbridge/reversals/{reversal.GetProperty("id").GetGuid()}/{decision.Action}")
        {
            Content = JsonContent.Create(decision.Body ?? new { }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(decision.Subject, [.. claims]));
        request.Headers.TryAddWithoutValidation("If-Match", decision.IfMatch ?? reversal.GetProperty("version").GetString());
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        return text.Length > 0 && JsonDocument.Parse(text).RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    /// <summary>A portal decision: the action and its body, who sends it, whether they signed in just now, the version they read.</summary>
    private sealed record Decision
    {
        public required string Action { get; init; }

        public object? Body { get; init; }

        public bool Recent { get; init; } = true;

        public string? IfMatch { get; init; }

        public string Subject { get; init; } = WeighbridgeHost.Controller;
    }

    private static object OtherSite() => new
    {
        code = "SUD",
        name = "Carrière Sud",
        type = "quarry",
        address = new { line = "Route de Sousse km 4", city = "Sousse", region = (string?)null, postalCode = "4000", country = "TN" },
        location = new { latitude = 35.8256, longitude = 10.6084 },
        boundary = (object?)null,
        timeZone = "UTC",
        currency = (string?)null,
    };
}
