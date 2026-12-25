using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Devices;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Tenancy;
using Karry.Host.Demo;
using Karry.Modules.Identity.Application;
using Karry.Modules.Materials.Application;
using Karry.Modules.Organization.Application;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Sales.Application;
using Karry.Modules.Tenancy.Application;
using Karry.Modules.Tenancy.Domain;
using Karry.Modules.Weighbridge.Application;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Karry.Host.IntegrationTests;

/// <summary>
/// The weighbridge at its peak (US-P3-OPS-01, sub-phases §P3.16a): many sites, each desk signing and uploading its
/// tickets through the real upload, numbers taken from each desk's own block. Nothing is refused, every ticket is stored
/// once, and each site's numbers are unique and without a gap. The sizes come from <c>PEAK_SITES</c> and
/// <c>PEAK_TICKETS</c> (a small run on every build; the nightly run uses 50 sites and 60 tickets: one peak hour of the
/// whole fleet, sent at once, so it measures far more than the 0.83 tickets a second that hour needs).
/// </summary>
[Trait("Story", "US-P3-OPS-01")]
public sealed class WeighbridgePeakTests : IAsyncLifetime
{
    private static readonly int Sites = Setting("PEAK_SITES", 5);
    private static readonly int TicketsPerSite = Setting("PEAK_TICKETS", 12);

    /// <summary>Uploads in flight at once: a server's requests wait for a database connection, as these do (the pool holds 20).</summary>
    private const int MaxUploadsAtOnce = 8;

    private const int TrucksPerSite = 5;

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
    [Trait("TestCase", "TC-P3-OPS-005")]
    public async Task Every_desk_sends_its_tickets_at_once_and_each_sites_numbers_stay_unique_and_without_a_gap()
    {
        var services = factory!.Services;
        var company = await ProvisionAsync(services);
        var desks = await EnrolDesksAsync(services, company);

        var watch = Stopwatch.StartNew();
        using var inFlight = new SemaphoreSlim(MaxUploadsAtOnce);
        var receipts = await Task.WhenAll(desks.Select(desk => SendAsync(services, desk, company, inFlight)));
        watch.Stop();

        receipts.SelectMany(r => r).Where(status => status != "accepted" && status != "conflict").Distinct().Should().BeEmpty("every ticket is stored");
        var expected = Sites * TicketsPerSite;
        (await CountAsync("SELECT count(*) FROM weighbridge.scale_tickets")).Should().Be(expected);
        (await CountAsync("SELECT count(*) FROM sync.unhandled_commands")).Should().Be(0);
        (await CountAsync(
            $"""
            SELECT count(*) FROM (
              SELECT site_id, count(*) AS tickets, count(DISTINCT number) AS numbers, max(number) - min(number) + 1 AS span
              FROM weighbridge.scale_tickets GROUP BY site_id) per_site
            WHERE tickets <> {TicketsPerSite} OR numbers <> {TicketsPerSite} OR span <> {TicketsPerSite}
            """)).Should().Be(0, "each site's numbers are unique and follow one another");
        (await CountAsync("SELECT count(DISTINCT site_id) FROM weighbridge.scale_tickets")).Should().Be(Sites);

        // The peak hour needs 60 tickets an hour a site: 0.83 a second for 50 sites. A run that is slower than that is a failure.
        (expected / watch.Elapsed.TotalSeconds).Should().BeGreaterThan(Sites * 60 / 3600d, "the peak hour's arrival rate");
        var line = $"{expected} tickets from {Sites} desks in {watch.Elapsed.TotalSeconds:F1} s ({expected / watch.Elapsed.TotalSeconds:F1} a second)";
        TestContext.Current.SendDiagnosticMessage(line);
        if (Environment.GetEnvironmentVariable("PEAK_REPORT") is { Length: > 0 } report)
        {
            await File.WriteAllTextAsync(report, line + Environment.NewLine, TestContext.Current.CancellationToken);
        }
    }

    private static int Setting(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), CultureInfo.InvariantCulture, out var value) && value > 0 ? value : fallback;

    private static string Time(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>A company with the sites, one product, two trucks and a price at every site.</summary>
    private static async Task<Company> ProvisionAsync(IServiceProvider services)
    {
        var slug = $"peak-{Guid.NewGuid():N}"[..13];
        var sites = Enumerable.Range(1, Sites).Select(i => new DemoSite(
            new SiteInput($"WB-{i:00}", $"Pont-bascule {i}", "quarry", new AddressInput("Route de la carrière", "Zaghouan", "Zaghouan", "1100", "TN"),
                new LocationInput(36.40, 10.14), null, "Africa/Tunis", null), DemoSeed.TwoTwelves, DemoSeed.Tunisia)).ToArray();
        // A truck is at one weighbridge at a time: each site has its own trucks (the same truck at 50 sites at once
        // would race on its turnaround flag; the handler fails and the tablet sends the command again, by design).
        var trucks = Enumerable.Range(1, Sites * TrucksPerSite).Select(i =>
            new TruckInput($"RC-{i:0000}-B", HaulerId: null, new TareInput(14_250m, new DateOnly(2026, 1, 15), "weighed"), MaxPayloadKg: 26_000m, Axles: "3")).ToArray();
        var data = new DemoSeed.DemoCompanyData(
            new UpdateTenantSettings("Pic SARL", "#1F4E79", "fr", "TND", "metric", "Africa/Tunis", 1),
            sites, [new MaterialInput("0/31.5", "Grave 0/31.5", "product", new DensityInput(null, 1.70m, 2.25m, 0.03m), null)], [], null,
            Desk: (new DemoSale("WB-01", "0/31.5", "TND", 95_000m), trucks));
        var id = await DemoSeed.SeedCompanyAsync(services, new ProvisionTenant(slug, "Pic", null), data, CancellationToken.None);

        await using var scope = services.CreateAsyncScope();
        DemoCaller.ActAsTenantAdmin(scope.ServiceProvider, id);
        var provider = scope.ServiceProvider;
        var product = (await provider.GetRequiredService<ProductOperations>().ListAsync(includeArchived: true, CancellationToken.None))[0].Id.Value;
        var siteIds = (await provider.GetRequiredService<ISiteDirectory>().ListAsync(CancellationToken.None)).ToDictionary(s => s.Code, s => s.Id);
        // "Today" is the company's day (Tunis, a fixed hour ahead of UTC, no summer time): between 23:00 and 24:00 UTC the UTC date is yesterday there.
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(1));
        var prices = provider.GetRequiredService<PriceListOperations>();
        foreach (var (code, site) in siteIds.Where(s => s.Key != "WB-01"))
        {
            var list = await prices.CreateAsync(new PriceListInput(site, CustomerId: null, "TND", today, [new PriceLineInput(product, 95_000m)]), CancellationToken.None);
            list.IsSuccess.Should().BeTrue($"the price list of {code}: {(list.IsSuccess ? string.Empty : list.Error.Code)}");
        }

        var registry = provider.GetRequiredService<TruckOperations>();
        var truckIds = new List<Guid>();
        for (var i = 1; i <= Sites * TrucksPerSite; i++)
        {
            truckIds.Add((await registry.SearchAsync($"RC-{i:0000}-B", status: null, haulerId: null, CancellationToken.None)).Value.Single().Id.Value);
        }
        return new Company(id, slug, product, [.. truckIds], siteIds.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => s.Value).ToArray());
    }

    /// <summary>One desk per site, enrolled, with the weighmaster who signs and a block of numbers as long as the run.</summary>
    private static async Task<List<Desk>> EnrolDesksAsync(IServiceProvider services, Company company)
    {
        await using var people = services.CreateAsyncScope();
        var ids = await people.ServiceProvider.GetRequiredService<DemoFieldUsersSeeder>().SeedAsync(company.Id, [new DemoPerson("Samir", "Ben Ali", "W1", "weighmaster")], CancellationToken.None);
        var desks = new List<Desk>();
        foreach (var (site, index) in company.Sites.Select((site, index) => (site, index)))
        {
            var tablet = await DemoTablet.EnrollAsync(services, new DemoPlace(company.Id, company.Slug, site), CancellationToken.None);
            await using var scope = services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(company.Id);
            var reserved = await scope.ServiceProvider.GetRequiredService<NumberingOperations>()
                .ReserveAsync(new DeviceCaller(tablet.DeviceId, site, Revoked: false, DateTimeOffset.UtcNow), TicketsPerSite, CancellationToken.None);
            reserved.IsSuccess.Should().BeTrue(reserved.IsSuccess ? string.Empty : reserved.Error.Code);
            desks.Add(new Desk(tablet, new DemoSigner(ids["W1"], "weighmaster"), reserved.Value.First, company.Trucks.Skip(index * TrucksPerSite).Take(TrucksPerSite).ToArray()));
        }

        return desks;
    }

    /// <summary>The desk's tickets, signed as the app signs them and sent in batches of twenty; what became of each.</summary>
    private static async Task<List<string>> SendAsync(IServiceProvider services, Desk desk, Company company, SemaphoreSlim inFlight)
    {
        var now = DateTimeOffset.UtcNow;
        var commands = Enumerable.Range(0, TicketsPerSite).Select(i =>
        {
            var at = now.AddSeconds(i - TicketsPerSite - 1);
            var id = Guid.CreateVersion7(at).ToString("D");
            var (first, second) = (desk.Tablet.Photo($"{id}-first"), desk.Tablet.Photo($"{id}-second"));
            var ticket = new JsonObject
            {
                ["ticketId"] = id,
                ["number"] = desk.FirstNumber + i,
                ["direction"] = "outbound",
                ["truckId"] = desk.Trucks[i % desk.Trucks.Length].ToString("D"),
                ["productId"] = company.Product.ToString("D"),
                ["firstPass"] = new JsonObject { ["kg"] = 14_250, ["at"] = Time(at.AddMinutes(-9)), ["source"] = "manual", ["photo"] = first },
                ["secondPass"] = new JsonObject { ["kg"] = 36_250, ["at"] = Time(at), ["source"] = "manual", ["photo"] = second },
            };
            var record = new DemoRecord(ticket, "weighbridge.scale_ticket", "ticketId", desk.Weighmaster) { At = at, Photos = [first, second] };
            return desk.Tablet.Command("weighbridge.ticket.issue.v1", desk.Tablet.Sign(record), at);
        }).ToList();

        var statuses = new List<string>();
        foreach (var batch in commands.Chunk(20))
        {
            await inFlight.WaitAsync();
            try
            {
                var receipt = await desk.Tablet.UploadAsync(services, batch, DateTimeOffset.UtcNow, CancellationToken.None);
                statuses.AddRange(receipt.Results.Select(r => r.Status is "accepted" or "conflict" ? r.Status : $"{r.Status} {r.Code}"));
            }
            finally
            {
                inFlight.Release();
            }
        }

        return statuses;
    }

    private async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(database.Admin);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private sealed record Company(TenantId Id, string Slug, Guid Product, Guid[] Trucks, Guid[] Sites);

    private sealed record Desk(DemoTablet Tablet, DemoSigner Weighmaster, long FirstNumber, Guid[] Trucks);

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
