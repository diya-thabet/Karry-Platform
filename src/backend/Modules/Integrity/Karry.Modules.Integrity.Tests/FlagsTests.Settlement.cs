using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Integrity.Application;
using Karry.Modules.Integrity.Contracts;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using static Karry.Modules.Integrity.Tests.IntegrityCalls;

namespace Karry.Modules.Integrity.Tests;

/// <summary>
/// Continuity gaps settled with a reason (US-P2-FO-08, ADR-0037 §7): one person proposes, another approves, a settled
/// gap is never raised again; "unexplained" or 48 h unsettled raises RULE-FO-11 once.
/// </summary>
public sealed partial class FlagsTests
{
    [Fact]
    [Trait("Story", "US-P2-FO-08")]
    public async Task A_gap_settled_by_one_person_and_approved_by_another_closes_with_its_reason_and_is_not_raised_again()
    {
        var tenant = await host.ProvisionAsync();
        var (meter, site, a, b) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await host.SyncAsync(tenant, new(new FlagSubject("meter", meter), IntegrityRules.Continuity, site, [Gap("a>b", a, b)]));
        var gap = (await ListAsync(Admin(tenant), "")).Single();

        using var proposed = await SettleAsync(new(tenant, gap, "settle", "admin-1") { Body = new { reason = "meter_replaced", comment = "New meter fitted on the 9th, photo in the work order." } });
        var proposal = await proposed.Content.ReadFromJsonAsync<JsonElement>(Ct);
        using var own = await SettleAsync(new(tenant, proposal, "settlement/approve", "admin-1"));
        using var approved = await SettleAsync(new(tenant, proposal, "settlement/approve", "admin-2"));
        await host.SyncAsync(tenant, new(new FlagSubject("meter", meter), IntegrityRules.Continuity, site, [Gap("a>b", a, b)]));

        proposed.StatusCode.Should().Be(HttpStatusCode.OK);
        proposal.GetProperty("settlement").GetProperty("reason").GetString().Should().Be("meter_replaced");
        proposal.GetProperty("settlement").GetProperty("proposedBy").GetString().Should().Be("admin-1");
        proposal.GetProperty("closedAt").ValueKind.Should().Be(JsonValueKind.Null, "a settlement waits for another person");
        own.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeAsync(own)).Should().Be("integrity.sod_own_settlement");
        approved.StatusCode.Should().Be(HttpStatusCode.OK);
        var closed = await approved.Content.ReadFromJsonAsync<JsonElement>(Ct);
        (closed.GetProperty("closeReason").GetString(), closed.GetProperty("closedBy").GetString()).Should().Be(("settled:meter_replaced", "admin-2"));
        (await ListAsync(Admin(tenant), "?status=all")).Should().ContainSingle("the gap still holds, but a settled key is never raised again");
        (await LedgerAsync(tenant)).Should().Equal(
            "integrity.flag_opened.v1|RULE-FO-01|", "integrity.flag_settlement_proposed.v1|RULE-FO-01|meter_replaced", "integrity.flag_closed.v1|RULE-FO-01|settled:meter_replaced");
    }

    [Fact]
    [Trait("Story", "US-P2-FO-08")]
    public async Task A_settlement_is_refused_without_a_reason_a_story_a_recent_sign_in_the_permission_or_the_current_version()
    {
        var tenant = await host.ProvisionAsync();
        var other = await host.ProvisionAsync();
        await host.SyncAsync(tenant, new(new FlagSubject("meter", Guid.CreateVersion7()), IntegrityRules.Continuity, Guid.CreateVersion7(), [Gap("a>b", Guid.CreateVersion7(), Guid.CreateVersion7())]));
        var gap = (await ListAsync(Admin(tenant), "")).Single();
        var story = "Towed to the workshop.";

        var refusals = new List<(HttpStatusCode, string?)>();
        foreach (var (body, subject, recent, ifMatch, company) in new (object, string, bool, string?, Guid)[]
        {
            (new { reason = "data_entry_error", comment = story }, "admin-1", true, null, tenant),
            (new { reason = "lost", comment = story }, "admin-1", true, null, tenant),
            (new { reason = "towing", comment = " " }, "admin-1", true, null, tenant),
            (new { reason = "towing", comment = story }, "admin-1", false, null, tenant),
            (new { reason = "towing", comment = story }, IntegrityHost.Operator, true, null, tenant),
            (new { reason = "towing", comment = story }, "admin-1", true, null, other),
            (new { reason = "towing", comment = story }, "admin-1", true, "\"1\"", tenant),
        })
        {
            using var response = await SettleAsync(new(company, gap, "settle", subject) { Body = body, Recent = recent, IfMatch = ifMatch ?? gap.GetProperty("version").GetString() });
            refusals.Add((response.StatusCode, await CodeAsync(response)));
        }

        using var nothing = await SettleAsync(new(tenant, gap, "settlement/approve", "admin-2"));

        refusals.Should().Equal(
            (HttpStatusCode.UnprocessableEntity, "integrity.correct_the_entry"),
            (HttpStatusCode.BadRequest, "integrity.settlement_reason_invalid"),
            (HttpStatusCode.BadRequest, "integrity.settlement_comment_required"),
            (HttpStatusCode.Unauthorized, PermissionMiddleware.StepUpCode),
            (HttpStatusCode.Forbidden, PermissionMiddleware.ForbiddenCode),
            (HttpStatusCode.NotFound, "integrity.flag_not_found"),
            (HttpStatusCode.Conflict, "request.version_conflict"));
        nothing.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ListAsync(Admin(tenant), "")).Single().GetProperty("settlement").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    [Trait("Story", "US-P2-FO-08")]
    public async Task A_person_who_signed_one_of_the_gaps_entries_neither_settles_nor_approves_it()
    {
        var tenant = await host.ProvisionAsync();
        var (driver, secondDriver, earlier, later) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        host.FieldAccountOf["controller-driver"] = driver;
        host.FieldAccountOf["controller-second"] = secondDriver;
        host.SignedBy[earlier] = driver;
        host.SignedBy[later] = secondDriver;
        await host.SyncAsync(tenant, new(new FlagSubject("meter", Guid.CreateVersion7()), IntegrityRules.Continuity, Guid.CreateVersion7(), [Gap("a>b", earlier, later)]));
        var gap = (await ListAsync(Admin(tenant), "")).Single();
        var body = new { reason = "towing", comment = "Moved on a low-loader." };

        using var own = await SettleAsync(new(tenant, gap, "settle", "controller-driver") { Body = body });
        using var proposed = await SettleAsync(new(tenant, gap, "settle", "admin-1") { Body = body });
        using var ownApproval = await SettleAsync(new(tenant, await proposed.Content.ReadFromJsonAsync<JsonElement>(Ct), "settlement/approve", "controller-second"));

        own.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeAsync(own)).Should().Be("integrity.sod_own_gap");
        proposed.StatusCode.Should().Be(HttpStatusCode.OK, "an office account with no field account signed nothing");
        ownApproval.StatusCode.Should().Be(HttpStatusCode.Forbidden, "the driver of the later segment does not approve it either");
        (await ListAsync(Admin(tenant), "")).Single().GetProperty("closedAt").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    [Trait("Story", "US-P2-FO-08")]
    public async Task Unexplained_raises_fraud_suspected_at_once_and_declining_keeps_the_gap_open()
    {
        var tenant = await host.ProvisionAsync();
        var meter = Guid.CreateVersion7();
        await host.SyncAsync(tenant, new(new FlagSubject("meter", meter), IntegrityRules.Continuity, Guid.CreateVersion7(), [Gap("a>b", Guid.CreateVersion7(), Guid.CreateVersion7())]));
        var gap = (await ListAsync(Admin(tenant), "")).Single();

        using var proposed = await SettleAsync(new(tenant, gap, "settle", "admin-1") { Body = new { reason = "unexplained", comment = "Nobody knows what ran the engine." } });
        using var declined = await SettleAsync(new(tenant, await proposed.Content.ReadFromJsonAsync<JsonElement>(Ct), "settlement/decline", "admin-2") { Body = new { comment = "Ask the night shift first." } });
        var run = await host.Services.GetRequiredService<RaiseUnsettledGaps>().RunAtAsync(DateTimeOffset.UtcNow.AddHours(49), Ct);

        declined.StatusCode.Should().Be(HttpStatusCode.OK);
        run.FailedTenants.Should().Be(0);
        var open = await ListAsync(Admin(tenant), "");
        var stillOpen = open.Single(f => f.GetProperty("rule").GetString() == IntegrityRules.Continuity);
        stillOpen.GetProperty("settlement").ValueKind.Should().Be(JsonValueKind.Null);
        stillOpen.GetProperty("fraudSuspectedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        var fraud = open.Single(f => f.GetProperty("rule").GetString() == IntegrityRules.FraudSuspected);
        (fraud.GetProperty("severity").GetString(), fraud.GetProperty("subject").GetProperty("id").GetGuid(), fraud.GetProperty("key").GetString())
            .Should().Be(("critical", meter, gap.GetProperty("id").GetGuid().ToString()));
        fraud.GetProperty("details").GetProperty("cause").GetString().Should().Be("unexplained");
        fraud.GetProperty("related")[0].GetProperty("id").GetGuid().Should().Be(gap.GetProperty("id").GetGuid());
        (await LedgerAsync(tenant)).Should().Contain("integrity.flag_settlement_declined.v1|RULE-FO-01|unexplained")
            .And.ContainSingle(e => e.StartsWith("integrity.flag_opened.v1|RULE-FO-11", StringComparison.Ordinal), "raised once, not again after 48 h");
    }

    [Fact]
    [Trait("Story", "US-P2-FO-08")]
    public async Task A_gap_left_unsettled_beyond_48_hours_raises_fraud_suspected_once_and_a_settled_one_does_not()
    {
        var tenant = await host.ProvisionAsync();
        var (left, settledMeter) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await host.SyncAsync(tenant, new(new FlagSubject("meter", left), IntegrityRules.Continuity, Guid.CreateVersion7(), [Gap("a>b", Guid.CreateVersion7(), Guid.CreateVersion7())]));
        await host.SyncAsync(tenant, new(new FlagSubject("meter", settledMeter), IntegrityRules.Continuity, Guid.CreateVersion7(), [Gap("c>d", Guid.CreateVersion7(), Guid.CreateVersion7())]));
        var settled = (await ListAsync(Admin(tenant), "")).Single(f => f.GetProperty("subject").GetProperty("id").GetGuid() == settledMeter);
        using (var proposed = await SettleAsync(new(tenant, settled, "settle", "admin-1") { Body = new { reason = "maintenance_run", comment = "Engine run by the fitter, job card 118." } }))
        {
            (await SettleAsync(new(tenant, await proposed.Content.ReadFromJsonAsync<JsonElement>(Ct), "settlement/approve", "admin-2"))).Dispose();
        }

        var raise = host.Services.GetRequiredService<RaiseUnsettledGaps>();
        await raise.RunAtAsync(DateTimeOffset.UtcNow.AddHours(47), Ct);
        var early = await FraudAsync(tenant);
        await raise.RunAtAsync(DateTimeOffset.UtcNow.AddHours(49), Ct);
        await raise.RunAtAsync(DateTimeOffset.UtcNow.AddHours(50), Ct);

        early.Should().BeEmpty("not 48 h yet");
        var fraud = (await FraudAsync(tenant)).Should().ContainSingle().Subject;
        fraud.GetProperty("subject").GetProperty("id").GetGuid().Should().Be(left);
        fraud.GetProperty("details").GetProperty("cause").GetString().Should().Be("unsettled_48h");
    }

    [Fact]
    public async Task A_flag_changes_only_by_closing_settling_or_raising_fraud_once_never_after_it_closed()
    {
        var tenant = await host.ProvisionAsync();
        await host.SyncAsync(tenant, new(new FlagSubject("meter", Guid.CreateVersion7()), IntegrityRules.Continuity, Guid.CreateVersion7(), [Gap("x", Guid.CreateVersion7())]));
        var where = $"WHERE tenant_id = '{tenant}'";

        await host.ExecuteAsync($"UPDATE integrity.flags SET settlement_reason = 'towing', settlement_comment = 'x', settlement_proposed_at = now() {where}");
        await host.ExecuteAsync($"UPDATE integrity.flags SET fraud_suspected_at = now() {where}");

        await FluentActions.Awaiting(() => host.ExecuteAsync($"UPDATE integrity.flags SET fraud_suspected_at = now() + interval '1 hour' {where}"))
            .Should().ThrowAsync<Npgsql.PostgresException>("RULE-FO-11 is raised once");
        await FluentActions.Awaiting(() => host.ExecuteAsync($"UPDATE integrity.flags SET key = 'y' {where}")).Should().ThrowAsync<Npgsql.PostgresException>();
        await host.ExecuteAsync($"UPDATE integrity.flags SET closed_at = now(), close_reason = 'settled:towing' {where}");
        await FluentActions.Awaiting(() => host.ExecuteAsync($"UPDATE integrity.flags SET settlement_reason = NULL, settlement_comment = NULL, settlement_proposed_at = NULL {where}"))
            .Should().ThrowAsync<Npgsql.PostgresException>("a closed flag stays as it was closed");
    }

    private async Task<List<JsonElement>> FraudAsync(Guid tenant) => await ListAsync(Admin(tenant), $"?rule={IntegrityRules.FraudSuspected}");

    /// <summary>One step of a settlement (<c>settle</c>, <c>settlement/approve</c> …) on the flag as the person read it, just after signing in.</summary>
    private sealed record SettlementStep(Guid Tenant, JsonElement Flag, string Action, string Subject)
    {
        public object Body { get; init; } = new { };

        public bool Recent { get; init; } = true;

        public string? IfMatch { get; init; } = Flag.GetProperty("version").GetString();
    }

    private Task<HttpResponseMessage> SettleAsync(SettlementStep step) =>
        host.SendAsync(ApiCall.Post($"/api/v1/integrity/flags/{step.Flag.GetProperty("id").GetGuid()}/{step.Action}", step.Body) with
        {
            Token = step.Recent ? Recent(step.Tenant, step.Subject) : TestTokens.ForTenant(step.Tenant, step.Subject),
            IfMatch = step.IfMatch,
        });

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        response.IsSuccessStatusCode ? null : (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();

    private async Task<List<string>> LedgerAsync(Guid tenant)
    {
        await using var connection = new Npgsql.NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT event_type || '|' || (payload::jsonb->>'rule') || '|' || coalesce(payload::jsonb->>'reason', '') FROM audit.ledger_entries "
            + $"WHERE tenant_id = '{tenant}' AND event_type LIKE 'integrity.flag%' ORDER BY seq", connection);
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }
}
