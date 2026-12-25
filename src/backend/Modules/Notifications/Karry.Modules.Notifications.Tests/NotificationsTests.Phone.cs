using System.Net.Http.Json;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Notifications.Application;
using Karry.Modules.Notifications.Contracts;
using Karry.Modules.Notifications.Domain;
using Karry.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Notifications.Tests;

/// <summary>Critical alerts on phones (US-P3-NOT-01 AC2, AC3): WhatsApp, or SMS when the person turned it off.</summary>
public sealed partial class NotificationsTests
{
    [Fact]
    [Trait("Story", "US-P3-NOT-01")]
    public async Task A_tank_variance_reaches_each_managers_phone_once_by_the_channel_they_kept_and_never_with_a_value()
    {
        var tenant = await host.ProvisionAsync();
        var site = Guid.CreateVersion7();
        var (onWhatsApp, onSms, neither, noPhone) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        host.People.Holders[("site-manager", site)] = [onWhatsApp, onSms, neither, noPhone];
        (host.People.Numbers[onWhatsApp], host.People.Numbers[onSms], host.People.Numbers[neither]) = ("+21620000001", "+21620000002", "+21620000003");
        await TurnOffAsync(tenant, "sms-person", onSms, "whatsapp");
        await TurnOffAsync(tenant, "quiet-person", neither, "whatsapp");
        await TurnOffAsync(tenant, "quiet-person", neither, "sms");
        var notice = new Notice(Guid.CreateVersion7(), NoticeTypes.TankVariance, new Dictionary<string, string> { ["litres"] = "150" }, "/assets/integrity", site);

        await host.PublishAsync(tenant, notice);
        await host.PublishAsync(tenant, notice);
        var jobs = host.Services.GetRequiredService<DeliverPhoneMessages>();
        await jobs.RunAtAsync(DateTimeOffset.UtcNow.AddMinutes(1), Ct);
        await jobs.RunAtAsync(DateTimeOffset.UtcNow.AddMinutes(2), Ct);

        var mine = host.Phones.Received.Where(m => m.Number.StartsWith("+2162000000", StringComparison.Ordinal)).ToList();
        mine.Select(m => (m.Channel, m.Number)).Should().BeEquivalentTo([("whatsapp", "+21620000001"), ("sms", "+21620000002")]);
        mine.Should().OnlyContain(m => m.Text.Contains("écart de stock") && m.Text.Contains("/assets/integrity") && !m.Text.Contains("150"));
        (await StatusAsync($"SELECT status || ' ' || last_error FROM notifications.message_deliveries WHERE tenant_id = '{tenant}' AND recipient_id = '{noPhone}'"))
            .Should().Be("Failed no_number", "a person with no number is given up, and it can be seen");
    }

    [Fact]
    [Trait("Story", "US-P3-NOT-01")]
    [Trait("TestCase", "TC-P3-NOT-001")]
    public async Task Beyond_the_months_quota_the_alert_goes_by_email_and_the_administrator_is_told_once()
    {
        var (tenant, site, admin) = (await host.ProvisionAsync(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var (first, second, third) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        host.People.Holders[("site-manager", site)] = [first, second, third];
        host.People.Holders[("tenant-admin", null)] = [admin];
        (host.People.Numbers[first], host.People.Numbers[second], host.People.Numbers[third]) = ("+21621000001", "+21621000002", "+21621000003");
        host.Plans.Monthly[tenant] = 1;

        await host.PublishAsync(tenant, new Notice(Guid.CreateVersion7(), NoticeTypes.TankVariance, new Dictionary<string, string>(), "/assets/integrity", site));
        await host.Services.GetRequiredService<DeliverPhoneMessages>().RunAtAsync(DateTimeOffset.UtcNow.AddMinutes(1), Ct);
        host.People.Holders.Remove(("tenant-admin", null), out _);

        host.Phones.Received.Count(m => m.Number.StartsWith("+2162100000", StringComparison.Ordinal)).Should().Be(1);
        (await StatusAsync($"SELECT count(*)::text FROM notifications.email_deliveries WHERE tenant_id = '{tenant}' AND kind = 'fallback'")).Should().Be("2");
        (await StatusAsync($"SELECT count(*) || ' ' || min(recipient_id::text) || ' ' || min(parameters::json ->> 'reason') FROM notifications.notifications WHERE tenant_id = '{tenant}' AND type = 'notifications.messages_blocked'"))
            .Should().Be($"1 {admin} over_quota");
    }

    [Fact]
    [Trait("Story", "US-P3-NOT-01")]
    [Trait("TestCase", "TC-P3-NOT-004")]
    public async Task A_message_the_provider_keeps_refusing_is_retried_then_given_up_visibly_and_emailed()
    {
        var (tenant, site, manager) = (await host.ProvisionAsync(), Guid.CreateVersion7(), Guid.CreateVersion7());
        host.People.Holders[("site-manager", site)] = [manager];
        host.People.Numbers[manager] = "+21622000001";
        host.Phones.Unreachable["+21622000001"] = true;

        await host.PublishAsync(tenant, new Notice(Guid.CreateVersion7(), NoticeTypes.TankVariance, new Dictionary<string, string>(), "/assets/integrity", site));
        for (var attempt = 1; attempt <= MessageDelivery.MaxAttempts; attempt++)
        {
            await host.Services.GetRequiredService<DeliverPhoneMessages>().RunAtAsync(DateTimeOffset.UtcNow.AddDays(attempt), Ct);
        }

        (await StatusAsync($"SELECT status || ' ' || attempts || ' ' || last_error FROM notifications.message_deliveries WHERE tenant_id = '{tenant}'"))
            .Should().Be("Failed 6 provider_failed");
        (await StatusAsync($"SELECT count(*)::text FROM notifications.email_deliveries WHERE tenant_id = '{tenant}' AND kind = 'fallback'")).Should().Be("1");
    }

    [Fact]
    [Trait("Story", "US-P3-NOT-01")]
    public async Task An_administrator_sees_each_message_and_what_became_of_it_never_another_companys()
    {
        var (tenant, other, site, manager) = (await host.ProvisionAsync(), await host.ProvisionAsync(), Guid.CreateVersion7(), Guid.CreateVersion7());
        host.People.Holders[("site-manager", site)] = [manager];
        await host.PublishAsync(tenant, new Notice(Guid.CreateVersion7(), NoticeTypes.TankVariance, new Dictionary<string, string>(), "/assets/integrity", site));
        await host.Services.GetRequiredService<DeliverPhoneMessages>().RunAtAsync(DateTimeOffset.UtcNow.AddMinutes(1), Ct);

        using var mine = await host.SendAsync(new(tenant, "admin", HttpMethod.Get, "/api/v1/notifications/messages"));
        using var theirs = await host.SendAsync(new(other, "admin", HttpMethod.Get, "/api/v1/notifications/messages"));

        var message = (await mine.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Ct)).EnumerateArray().Single();
        (message.GetProperty("recipientId").GetGuid(), message.GetProperty("channel").GetString(), message.GetProperty("status").GetString(), message.GetProperty("error").GetString())
            .Should().Be((manager, "whatsapp", "failed", "no_number"));
        (await theirs.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Ct)).GetArrayLength().Should().Be(0);
    }

    private async Task<string> StatusAsync(string sql)
    {
        await using var connection = new Npgsql.NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    private async Task TurnOffAsync(Guid tenant, string person, Guid user, string channel)
    {
        host.People.UserOf[$"{person}-{tenant}"] = user;
        using var off = await PutAsync(TestTokens.ForTenant(tenant, $"{person}-{tenant}"), $"/api/v1/notifications/preferences/fuel.tank_variance/{channel}", enabled: false);
        off.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, await off.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    [Trait("TestCase", "TC-P3-GRW-001")]
    public async Task A_demo_company_hears_in_the_app_only_and_nothing_leaves_for_a_phone_an_inbox_or_a_browser()
    {
        var (tenant, site, executive) = (await host.ProvisionAsync(), Guid.CreateVersion7(), Guid.CreateVersion7());
        host.People.Holders[("executive", null)] = [executive];
        host.People.UserOf[$"exec-{tenant}"] = executive;
        (host.People.Numbers[executive], host.People.Contacts[executive]) = ("+21622000001", new NoticeContact($"demo-{tenant:N}@karry.test", "Demo"));
        await MarkDemoAsync(tenant);

        await host.PublishAsync(tenant, new Notice(Guid.CreateVersion7(), NoticeTypes.FraudSuspected, new Dictionary<string, string>(), "/assets/integrity", site));
        await host.Services.GetRequiredService<DeliverPhoneMessages>().RunAtAsync(DateTimeOffset.UtcNow.AddMinutes(1), Ct);

        (await TypesAsync(tenant, "exec")).Should().Contain(NoticeTypes.FraudSuspected, "the demo's notification centre still shows it");
        var sent = new[] { "message_deliveries", "email_deliveries", "push_pings" };
        (await StatusAsync("SELECT " + string.Join(" + ", sent.Select(table => $"(SELECT count(*) FROM notifications.{table} WHERE tenant_id = '{tenant}')")) + " || ''")).Should().Be("0");
        host.Phones.Received.Should().NotContain(m => m.Number == "+21622000001");
    }

    private async Task MarkDemoAsync(Guid tenant)
    {
        await using var admin = new Npgsql.NpgsqlConnection(host.Database.Owner);
        await admin.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand($"UPDATE tenancy.tenants SET demo_expires_at = now() + interval '30 days' WHERE id = '{tenant}'", admin);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
