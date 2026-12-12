using Karry.BuildingBlocks.Persistence;
using Karry.Host.Demo;
using Karry.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Karry.Host.IntegrationTests;

/// <summary>
/// The demo company generator (US-P3-GRW-01, ADR-0054) run for real on a clean database: the company, its machines and
/// storages, and four months of signed records uploaded as tablets upload them.
/// </summary>
[Trait("Story", "US-P3-GRW-01")]
public sealed class DemoCompanyTests : IAsyncLifetime
{
    private PostgresServer? server;
    private Factory? factory;
    private KarryDatabase database = null!;

    public async ValueTask InitializeAsync()
    {
        server = await PostgresServer.StartAsync();
        database = await server.NewKarryDatabaseAsync();
        factory = new Factory(database.App);
        await MigrationRunner.MigrateAsync(factory.Services, database.Owner, CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        factory?.Dispose();
        if (server is not null)
        {
            await server.DisposeAsync();
        }
    }

    [Fact]
    [Trait("TestCase", "TC-P3-GRW-001")]
    public async Task A_company_is_made_of_invented_data_and_its_records_arrive_as_a_real_tablets_do()
    {
        var generator = factory!.Services.GetRequiredService<DemoCompanyGenerator>();
        generator.Days = 6;

        var made = await generator.RunAsync(TestContext.Current.CancellationToken);

        made.Records.Should().BeGreaterThan(100);
        var tenant = made.Id.Value;
        (await CountAsync($"SELECT count(*) FROM sync.inbox WHERE tenant_id = '{tenant}'")).Should().Be(made.Records);
        (await CountAsync($"SELECT count(*) FROM sync.unhandled_commands WHERE tenant_id = '{tenant}'")).Should().Be(0);
        var stored = await CountAsync(
            "SELECT (SELECT count(*) FROM fuel.dispenses) + (SELECT count(*) FROM fuel.deliveries) + (SELECT count(*) FROM fuel.dips)"
            + " + (SELECT count(*) FROM fieldops.shift_entries) + (SELECT count(*) FROM weighbridge.scale_tickets)");
        stored.Should().Be(made.Records);
        // A shift is two commands and two versions; the first days have shifts of one machine per site and the desk's tickets.
        (await CountAsync("SELECT count(*) FROM fieldops.shift_entries WHERE status <> 'open'")).Should().BeGreaterThan(0);
        (await CountAsync("SELECT count(*) FROM weighbridge.scale_tickets")).Should().BeGreaterThan(10);
        // The shifts' readings come from the refuels, so the meter rules find nothing wrong with them.
        (await CountAsync("SELECT count(*) FROM integrity.flags WHERE rule IN ('RULE-FO-01', 'RULE-FO-02', 'RULE-FUEL-03')")).Should().Be(0);
        (await CountAsync("SELECT count(*) FROM assets.assets")).Should().Be(40);
        (await CountAsync("SELECT count(*) FROM integrity.flags")).Should().BeGreaterThan(0);
        (await CountAsync($"SELECT count(*) FROM tenancy.tenants WHERE id = '{tenant}' AND demo_expires_at > now() + interval '29 days'")).Should().Be(1);
        // A demo company is never written to: nothing queued for a phone, an inbox or a browser (TC-P3-GRW-001).
        (await CountAsync("SELECT (SELECT count(*) FROM notifications.message_deliveries) + (SELECT count(*) FROM notifications.email_deliveries) + (SELECT count(*) FROM notifications.push_pings)"))
            .Should().Be(0);
    }

    private async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(database.Admin);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private sealed class Factory(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Karry", connectionString);
            builder.UseSetting("Logging:LogLevel:Default", "Warning");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddDemoClock();
                services.AddDemoGenerator();
            });
        }
    }
}
