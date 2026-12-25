using Karry.BuildingBlocks.Outbox;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Integrity.Infrastructure;
using Karry.Modules.Notifications.Contracts;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Karry.Modules.Integrity.Tests.IntegrityCalls;

namespace Karry.Modules.Integrity.Tests;

/// <summary>
/// Flags people must hear of (ADR-0039 §2, US-P2-NOT-01): when the Integrity outbox delivers a flag's opening, a missing
/// end goes to the site's managers and a fraud suspicion to executives and administrators, once each, in the dispatch's
/// transaction; a continuity gap waits for the console. A second dispatch publishes nothing again.
/// </summary>
[Trait("Story", "US-P2-NOT-01")]
public sealed class FlagNoticesTests(IntegrityHost host) : IClassFixture<IntegrityHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_missing_end_notifies_its_site_once_and_a_continuity_gap_notifies_nobody()
    {
        var tenant = await host.ProvisionAsync();
        var (site, entry) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await host.SyncAsync(tenant, Found(new FlagSubject("shift_entry", entry), IntegrityRules.MissingEnd, site, "open-segment"));
        await host.SyncAsync(tenant, Found(new FlagSubject("meter", Guid.CreateVersion7()), IntegrityRules.Continuity, site, "a>b"));

        await DispatchAsync();
        await DispatchAsync();

        var notice = Of(tenant).Should().ContainSingle("the continuity gap waits for the console; the missing end is told once").Subject;
        (notice.Type, notice.SiteId, notice.Link).Should().Be((NoticeTypes.MissingEnd, site, "/assets/integrity"));
        notice.Parameters["subjectType"].Should().Be("shift_entry");
        notice.Parameters["subjectId"].Should().Be(entry.ToString("D"));
        notice.Parameters["flagId"].Should().Be(await FlagIdAsync(tenant, IntegrityRules.MissingEnd));
        notice.Person.Should().BeNull("the audience is a role on the site, not one person");
    }

    [Fact]
    [Trait("TestCase", "TC-P3-FUEL-004")]
    public async Task A_tank_variance_notifies_its_sites_managers_once_and_another_fuel_rule_notifies_nobody()
    {
        var tenant = await host.ProvisionAsync();
        var (site, storageDay) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await host.SyncAsync(tenant, Found(new FlagSubject("fuel_storage_day", storageDay), IntegrityRules.TankVariance, site, "2026-12-09"));
        await host.SyncAsync(tenant, Found(new FlagSubject("fuel_dispense", Guid.CreateVersion7()), IntegrityRules.DispenseOverTank, site, "over-tank"));

        await DispatchAsync();
        await DispatchAsync();

        var notice = Of(tenant).Should().ContainSingle("only the tank variance is told, once").Subject;
        (notice.Type, notice.SiteId, notice.Link).Should().Be((NoticeTypes.TankVariance, site, "/assets/integrity"));
        notice.Parameters["subjectType"].Should().Be("fuel_storage_day");
        notice.Parameters["subjectId"].Should().Be(storageDay.ToString("D"));
    }

    [Fact]
    public async Task An_unexplained_gap_raises_a_fraud_suspicion_that_the_executives_hear_of()
    {
        var tenant = await host.ProvisionAsync();
        var (site, meter) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await host.SyncAsync(tenant, Found(new FlagSubject("meter", meter), IntegrityRules.Continuity, site, "a>b"));
        var gap = await FlagIdAsync(tenant, IntegrityRules.Continuity);

        using var flags = await host.FlagsAsync(Admin(tenant), "?status=all");
        var version = (await flags.ItemsAsync()).Single(f => f.GetProperty("id").GetGuid() == Guid.Parse(gap)).GetProperty("version").GetString();

        using var proposed = await host.SendAsync(ApiCall.Post($"/api/v1/integrity/flags/{gap}/settle", new { reason = "unexplained", comment = "Nobody knows who ran the engine at night." }) with
        {
            Token = Recent(tenant, "admin-1"),
            IfMatch = version,
        });
        proposed.IsSuccessStatusCode.Should().BeTrue(await proposed.Content.ReadAsStringAsync(Ct));
        await DispatchAsync();

        var notice = Of(tenant).Should().ContainSingle().Subject;
        (notice.Type, notice.SiteId).Should().Be((NoticeTypes.FraudSuspected, site));
        notice.Parameters["subjectId"].Should().Be(meter.ToString("D"));
        notice.Parameters["flagId"].Should().Be(await FlagIdAsync(tenant, IntegrityRules.FraudSuspected));
    }

    private IEnumerable<Notice> Of(Guid tenant) =>
        host.Notices.Published.Where(n => Tenants.TryGetValue(n.SourceEventId, out var t) && t == tenant);

    // The notices carry the outbox message ID, not the tenant: map each message back to its tenant.
    private Dictionary<Guid, Guid> Tenants
    {
        get
        {
            using var connection = new NpgsqlConnection(host.Database.Admin);
            connection.Open();
            using var command = new NpgsqlCommand("SELECT id, tenant_id FROM integrity.outbox_messages", connection);
            using var reader = command.ExecuteReader();
            var map = new Dictionary<Guid, Guid>();
            while (reader.Read())
            {
                map[reader.GetGuid(0)] = reader.GetGuid(1);
            }

            return map;
        }
    }

    private async Task DispatchAsync() =>
        await host.Services.GetRequiredService<OutboxDispatcher<IntegrityDbContext>>().DispatchPendingAsync(1000, Ct);

    /// <summary>What a rule finds on a subject: one finding, linked to an entry and shown by a photo.</summary>
    private static RuleFindings Found(FlagSubject subject, string rule, Guid site, string key) =>
        new(subject, rule, site, [new Finding(key, [new FlagSubject("shift_entry", Guid.CreateVersion7())], ["sha256:" + new string('a', 64)], new Dictionary<string, string>())]);

    private async Task<string> FlagIdAsync(Guid tenant, string rule) =>
        (await host.ScalarAsync<string>($"SELECT id::text FROM integrity.flags WHERE tenant_id = '{tenant}' AND rule = '{rule}'"));
}
