using Karry.Modules.Notifications.Application;
using Karry.Modules.Notifications.Contracts;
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
        var tenant = await ProvisionAsync();
        var site = Guid.CreateVersion7();
        var (onWhatsApp, onSms, neither, noPhone) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        host.People.Holders[("site-manager", site)] = [onWhatsApp, onSms, neither, noPhone];
        (host.People.Numbers[onWhatsApp], host.People.Numbers[onSms], host.People.Numbers[neither]) = ("+21620000001", "+21620000002", "+21620000003");
        await TurnOffAsync(tenant, "sms-person", onSms, "whatsapp");
        await TurnOffAsync(tenant, "quiet-person", neither, "whatsapp");
        await TurnOffAsync(tenant, "quiet-person", neither, "sms");
        var notice = new Notice(Guid.CreateVersion7(), NoticeTypes.TankVariance, new Dictionary<string, string> { ["litres"] = "150" }, "/assets/integrity", site);

        await PublishAsync(tenant, notice);
        await PublishAsync(tenant, notice);
        var jobs = host.Services.GetRequiredService<DeliverPhoneMessages>();
        await jobs.RunAtAsync(DateTimeOffset.UtcNow.AddMinutes(1), Ct);
        await jobs.RunAtAsync(DateTimeOffset.UtcNow.AddMinutes(2), Ct);

        var mine = host.Phones.Received.Where(m => m.Number.StartsWith("+2162000000", StringComparison.Ordinal)).ToList();
        mine.Select(m => (m.Channel, m.Number)).Should().BeEquivalentTo([("whatsapp", "+21620000001"), ("sms", "+21620000002")]);
        mine.Should().OnlyContain(m => m.Text.Contains("écart de stock") && m.Text.Contains("/assets/integrity") && !m.Text.Contains("150"));
        (await StatusAsync($"SELECT status || ' ' || last_error FROM notifications.message_deliveries WHERE tenant_id = '{tenant}' AND recipient_id = '{noPhone}'"))
            .Should().Be("Failed no_number", "a person with no number is given up, and it can be seen");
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
}
