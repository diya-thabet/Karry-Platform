using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Notifications.Application;
using Karry.Modules.Notifications.Contracts;
using Karry.Modules.Notifications.Infrastructure;
using Karry.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Notifications.Tests;

/// <summary>The monthly report's notice (US-P3-INT-02 AC3): the company's executives and administrators, in app and by e-mail.</summary>
public sealed partial class NotificationsTests
{
    [Fact]
    [Trait("Story", "US-P3-INT-02")]
    public async Task The_monthly_report_is_announced_and_emailed_once_to_executives_and_administrators()
    {
        var tenant = await host.ProvisionAsync();
        var (executive, admin, manager) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        host.People.Holders[("executive", null)] = [executive];
        host.People.Holders[("tenant-admin", null)] = [admin];
        host.People.Holders[("site-manager", null)] = [manager];
        var notice = new Notice(Guid.CreateVersion7(), NoticeTypes.MonthlyReport, new Dictionary<string, string> { ["month"] = "2026-11", ["savedLitres"] = "45.0" }, "/reports", null);

        await host.PublishAsync(tenant, notice);
        await host.PublishAsync(tenant, notice);
        // The people are shared by the class: nobody else's notices may reach these.
        foreach (var role in new[] { "executive", "tenant-admin", "site-manager" })
        {
            host.People.Holders.Remove((role, null), out _);
        }

        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new TenantId(tenant));
        var mails = await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().EmailDeliveries
            .AsNoTracking().Where(d => d.Kind == NoticeMail.Kind).ToListAsync(Ct);
        mails.Select(m => m.RecipientId).Should().BeEquivalentTo([executive, admin]);
        mails.Should().OnlyContain(m => m.Text.Contains("2026-11") && m.Text.Contains("/reports") && !m.Text.Contains("45.0"));
    }
}
