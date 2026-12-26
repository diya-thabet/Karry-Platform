using System.Net;
using Karry.Testing;
using Npgsql;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>The list of work orders is the newest of the caller's own sites, and says when it leaves some out (US-P4-MNT-08).</summary>
[Trait("Story", "US-P4-MNT-08")]
public sealed class WorkOrderListTests(MaintenanceHost host) : IClassFixture<MaintenanceHost>
{
    [Fact]
    public async Task A_site_with_one_old_order_sees_it_behind_the_many_newer_ones_of_another()
    {
        var tenant = await WorkOrderCalls.TenantAsync(host);
        var (busy, quiet) = (new Excavated(Guid.CreateVersion7()), new Excavated(Guid.CreateVersion7()));
        var admin = new WorkOrderCalls(host, TestTokens.ForTenant(tenant));
        await FiveHundredMoreAsync(await admin.OrderAsync(busy));
        await AgeAsync(await admin.OrderAsync(quiet));

        var everything = await admin.ListAsync();
        var onQuiet = await ManagerOf(tenant, quiet).ListAsync();
        var onNeither = await ManagerOf(tenant, new Excavated(Guid.CreateVersion7())).ListAsync();

        everything.Should().Be((500, true), "there are 502");
        onQuiet.Should().Be((1, false));
        onNeither.Should().Be((0, false));
    }

    [Fact]
    public async Task Work_does_not_start_on_a_machine_retired_since_it_was_planned()
    {
        var admin = new WorkOrderCalls(host, TestTokens.ForTenant(await WorkOrderCalls.TenantAsync(host)));
        var site = Guid.CreateVersion7();
        host.SiteOf[MaintenanceHost.Mechanic] = site;
        var order = await admin.OrderAsync(new Excavated(site));
        await admin.ActAsync(order, new { action = "approve" });
        var plan = new { start = "2026-12-20T08:00:00Z", end = "2026-12-20T12:00:00Z", mechanics = new[] { MaintenanceHost.Mechanic } };
        (await admin.ActAsync(order, new { action = "schedule", plan })).StatusCode.Should().Be(HttpStatusCode.OK);
        host.Registry.Retire(order.Machine);

        var refused = await admin.ActAsync(order, new { action = "start" });

        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await WorkOrderCalls.Json(refused)).GetProperty("code").GetString().Should().Be("maintenance.workorder_machine_retired");
        (await admin.ActAsync(order, new { action = "cancel", reason = "The machine is gone" })).StatusCode.Should().Be(HttpStatusCode.OK, "the order can still be put away");
    }

    private WorkOrderCalls ManagerOf(Guid tenant, Excavated on)
    {
        host.SiteOf[MaintenanceHost.SiteManager] = on.Site;
        return new WorkOrderCalls(host, TestTokens.ForTenant(tenant, subject: MaintenanceHost.SiteManager));
    }

    /// <summary>The same order five hundred times more, each a little newer, written straight into the table.</summary>
    private Task FiveHundredMoreAsync(PlacedOrder order) => AsAdminAsync($"""
        INSERT INTO maintenance.work_orders
        SELECT (jsonb_populate_record(w, jsonb_build_object('id', gen_random_uuid(), 'sequence', 1000 + n, 'requested_at', w.requested_at + n * interval '1 millisecond'))).*
        FROM maintenance.work_orders w, generate_series(1, 500) n WHERE w.id = '{order.Id}'
        """);

    private Task AgeAsync(PlacedOrder order) =>
        AsAdminAsync($"UPDATE maintenance.work_orders SET requested_at = requested_at - interval '90 days' WHERE id = '{order.Id}'");

    private async Task AsAdminAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(host.Database.Admin);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
