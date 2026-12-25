using System.Diagnostics;
using Karry.BuildingBlocks.Authorization;
using Karry.Modules.Assets.Application;
using Karry.Modules.Fuel.Application;
using Karry.Modules.Fuel.Domain;
using Karry.Modules.Identity.Application;
using Karry.Modules.Materials.Application;
using Karry.Modules.Organization.Application;
using Karry.Modules.Organization.Contracts;
using Karry.Modules.Tenancy.Application;
using Karry.Modules.Tenancy.Domain;
using Karry.SharedKernel.Tenancy;

namespace Karry.Host.Demo;

/// <summary>What a generated company is: its slug, ID, the number of records replayed, and how long it took.</summary>
internal sealed record DemoCompanyResult(string Slug, TenantId Id, int Records, TimeSpan Took);

/// <summary>
/// A demo company made of nothing but invented data (US-P3-GRW-01, ADR-0054): two sites, 40 machines, four months of
/// deliveries, refuels and dips, shifts around the anomalies and a weighbridge's tickets, with what the rules must find. It goes through the same operations and the same
/// upload as a real company, on a clock moved to when each record happened, so the books, flags and ledger are the real ones.
/// </summary>
internal sealed class DemoCompanyGenerator(IServiceProvider services, DemoClock clock)
{
    private static readonly string[] Names = ["Carrières du Haut Atlas", "Agrégats de la Medjerda", "Granulats du Cap Bon", "Pierres de Zaghouan", "Carrières de l’Oued Sud"];

    private static readonly string[] SiteCodes = ["CAR-HAUT", "LAV-OUED"];

    private static readonly (string First, string Last)[] Crew =
        [("Karim", "Ben Salah"), ("Walid", "Trabelsi"), ("Sami", "Mansouri"), ("Hatem", "Jebali")];

    private readonly Dictionary<string, Guid> sites = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid> storages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Guid Asset, Guid Meter)> machines = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DemoRecordContext> crews = new(StringComparer.Ordinal);
    private DemoDesk desk = null!;
    /// <summary>Replays only the first days of the history (a test of the generator; the command replays all of it).</summary>
    public int Days { get; set; } = int.MaxValue;

    private TenantId tenant;
    private DemoHistory history = null!;

    public async Task<DemoCompanyResult> RunAsync(CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var now = clock.GetUtcNow();
        history = DemoHistory.Load(DateOnly.FromDateTime(now.UtcDateTime));
        var slug = $"demo-{Guid.NewGuid():N}"[..13];
        var name = Names[Math.Abs(slug.GetHashCode(StringComparison.Ordinal)) % Names.Length];
        try
        {
            tenant = await ProvisionAsync(slug, name, now, cancellationToken).ConfigureAwait(false);
            clock.Pin(new DateTimeOffset(history.FirstDay.ToDateTime(new TimeOnly(5, 0)), TimeSpan.Zero).AddDays(-1));
            await RegisterMachinesAsync(cancellationToken).ConfigureAwait(false);
            await RegisterStoragesAsync(cancellationToken).ConfigureAwait(false);
            await EnrollCrewsAsync(slug, cancellationToken).ConfigureAwait(false);
            var records = await ReplayAsync(cancellationToken).ConfigureAwait(false);
            return new DemoCompanyResult(slug, tenant, records, watch.Elapsed);
        }
        finally
        {
            clock.Release();
            foreach (var crew in crews.Values)
            {
                crew.Tablet.Dispose();
            }
        }
    }

    private async Task<TenantId> ProvisionAsync(string slug, string name, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var data = new DemoSeed.DemoCompanyData(
            new UpdateTenantSettings($"{name} SARL", "#1F4E79", "fr", "TND", "metric", "Africa/Tunis", 1),
            [
                new DemoSite(new SiteInput(SiteCodes[0], "Carrière du Haut Atlas", "quarry", new AddressInput("Route de la carrière", "Zaghouan", "Zaghouan", "1100", "TN"),
                    new LocationInput(36.402, 10.143), null, "Africa/Tunis", null), DemoSeed.TwoTwelves, DemoSeed.Tunisia),
                new DemoSite(new SiteInput(SiteCodes[1], "Laverie de l’Oued", "sand-washing", new AddressInput("Zone industrielle", "Zaghouan", "Zaghouan", "1100", "TN"),
                    new LocationInput(36.41, 10.15), null, "Africa/Tunis", null), DemoSeed.TwoTwelves, DemoSeed.Tunisia),
            ],
            [new MaterialInput("0/31.5", "Grave 0/31.5", "product", new DensityInput(null, 1.70m, 2.25m, 0.03m), null)], [], null, ExtraAssets: history.Machines.Count);
        var id = await DemoSeed.SeedCompanyAsync(services, new ProvisionTenant(slug, name, null, now.AddDays(30)), data, cancellationToken).ConfigureAwait(false);
        await using var scope = services.CreateAsyncScope();
        DemoCaller.ActAsTenantAdmin(scope.ServiceProvider, id);
        foreach (var site in await scope.ServiceProvider.GetRequiredService<ISiteDirectory>().ListAsync(cancellationToken).ConfigureAwait(false))
        {
            sites[site.Code] = site.Id;
        }

        return id;
    }

    private string SiteOf(string historySite) => SiteCodes[history.Sites.ToList().IndexOf(historySite)];

    private async Task RegisterMachinesAsync(CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        DemoCaller.ActAsTenantAdmin(scope.ServiceProvider, tenant);
        var assets = scope.ServiceProvider.GetRequiredService<AssetOperations>();
        var meters = scope.ServiceProvider.GetRequiredService<MeterOperations>();
        var installed = history.FirstDay.AddDays(-60);
        foreach (var machine in history.Machines)
        {
            var (type, make, model) = Model(machine.Type);
            var meter = new MeterInput("hours", Math.Max(0m, Math.Floor(machine.FirstMeter) - 5m), installed);
            var input = new AssetInput(machine.Code, $"{type} {machine.Code}", type, make, model, $"DEMO-{machine.Code}", null, 2020, installed, sites[SiteOf(machine.Site)], [meter]);
            var registered = Done(await assets.RegisterAsync(input, cancellationToken).ConfigureAwait(false), machine.Code);
            Done(await assets.SetFuelTankAsync(registered.Id, machine.TankLitres, cancellationToken).ConfigureAwait(false), $"{machine.Code} tank");
            var hours = Done(await meters.ListAsync(registered.Id, cancellationToken).ConfigureAwait(false), $"{machine.Code} meter").Single();
            machines[machine.Id] = (registered.Id.Value, hours.Id.Value);
        }
    }

    private static (string Type, string Make, string Model) Model(string type) => type switch
    {
        "excavator" => ("excavator", "Caterpillar", "336"),
        "loader" => ("wheel-loader", "Volvo", "L150H"),
        _ => ("haul-truck", "Komatsu", "HD465-8"),
    };

    private async Task RegisterStoragesAsync(CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        DemoCaller.ActAsTenantAdmin(scope.ServiceProvider, tenant);
        var registry = scope.ServiceProvider.GetRequiredService<StorageOperations>();
        var calibrations = scope.ServiceProvider.GetRequiredService<CalibrationOperations>();
        var openings = scope.ServiceProvider.GetRequiredService<OpeningStockOperations>();
        foreach (var (storage, index) in history.Storages.Select((s, i) => (s, i)))
        {
            var tank = storage.Kind == "fixed_tank";
            var input = new StorageInput
            {
                SiteId = sites[SiteOf(storage.Site)],
                Code = $"{(tank ? 'T' : 'B')}-{index + 1:00}",
                Kind = tank ? "tank" : "bowser",
                Product = "diesel",
                Name = tank ? "Cuve gasoil" : "Citerne mobile",
                CapacityLitres = storage.CapacityLitres,
            };
            var registered = Done(await registry.RegisterAsync(input, cancellationToken).ConfigureAwait(false), input.Code);
            Done(await calibrations.AddAsync(registered.Id, new CalibrationInput { Csv = storage.Calibration }, cancellationToken).ConfigureAwait(false), $"{input.Code} table");
            Done(await openings.RecordAsync(registered.Id, new OpeningStockInput { DipCm = storage.OpeningDipCm }, cancellationToken).ConfigureAwait(false), $"{input.Code} opening");
            storages[storage.Id] = registered.Id.Value;
        }
    }

    private async Task EnrollCrewsAsync(string slug, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var people = history.Sites.SelectMany((site, i) => Crew.Skip(i * 2).Take(2).Select((person, j) =>
            new DemoPerson(person.First, person.Last, $"D{i + 1}{j + 1}", "operator"))).Append(new DemoPerson("Samir", "Ben Ali", "W1", "weighmaster")).ToList();
        var ids = await scope.ServiceProvider.GetRequiredService<DemoFieldUsersSeeder>().SeedAsync(tenant, people, cancellationToken).ConfigureAwait(false);
        foreach (var (site, i) in history.Sites.Select((s, i) => (s, i)))
        {
            var tablet = await DemoTablet.EnrollAsync(services, new DemoPlace(tenant, slug, sites[SiteCodes[i]]), cancellationToken).ConfigureAwait(false);
            crews[site] = new DemoRecordContext(tablet, new DemoSigner(ids[$"D{i + 1}1"], "operator"), new DemoSigner(ids[$"D{i + 1}2"], "operator"))
            {
                Weighmaster = i == 0 ? new DemoSigner(ids["W1"], "weighmaster") : null,
            };
        }

        var first = history.Sites[0];
        desk = await DemoDesk.OpenAsync(services, new DemoDeskSetup(new DemoPlace(tenant, slug, sites[SiteCodes[0]]), crews[first].Tablet, history), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Each day, every site's tablet uploads what happened at its site (the sites at once); the modules' events are handled before the next day.</summary>
    private async Task<int> ReplayAsync(CancellationToken cancellationToken)
    {
        var outboxes = services.GetRequiredService<DemoOutboxes>();
        var totalizers = history.Storages.ToDictionary(s => s.Id, _ => 5_000m, StringComparer.Ordinal);
        var replayed = 0;
        foreach (var day in history.Events.GroupBy(e => DateOnly.FromDateTime(e.At.UtcDateTime)).OrderBy(g => g.Key).Take(Days))
        {
            var uploads = day.GroupBy(e => e.Site).Select(site => (Crew: crews[site.Key], Commands: site.Select(e => Command(crews[site.Key], e, totalizers)).ToList())).ToList();
            var endOfDay = day.Max(e => e.At).AddMinutes(1);
            clock.Pin(endOfDay);
            await Task.WhenAll(uploads.Select(u => UploadAsync(u.Crew, u.Commands, endOfDay, cancellationToken))).ConfigureAwait(false);
            await outboxes.DrainAsync(services, cancellationToken).ConfigureAwait(false);
            replayed += uploads.Sum(u => u.Commands.Count);
        }

        return replayed;
    }

    private async Task UploadAsync(DemoRecordContext crew, IReadOnlyList<Karry.Modules.Sync.Application.UploadedCommand> commands, DateTimeOffset at, CancellationToken cancellationToken)
    {
        foreach (var batch in commands.Chunk(100))
        {
            var receipt = await crew.Tablet.UploadAsync(services, batch, at, cancellationToken).ConfigureAwait(false);
            var refused = receipt.Results.FirstOrDefault(r => r.Status is not ("accepted" or "conflict"));
            if (refused is not null)
            {
                throw new InvalidOperationException($"Demo upload of {at:yyyy-MM-dd}: {refused.Status} {refused.Code}");
            }
        }
    }

    private Karry.Modules.Sync.Application.UploadedCommand Command(DemoRecordContext crew, HistoryEvent e, Dictionary<string, decimal> totalizers)
    {
        var record = DemoRecords.Of(crew, e, new DemoIds(storages, machines) { Desk = desk }, totalizers);
        var type = e.Kind switch
        {
            "shiftStarts" => "fieldops.shift_entry.start.v1",
            "shiftEnds" => "fieldops.shift_entry.end.v1",
            "tickets" => "weighbridge.ticket.issue.v1",
            _ => record.Type + ".record.v1",
        };
        return crew.Tablet.Command(type, crew.Tablet.Sign(record), e.At);
    }

    private static T Done<T>(Karry.SharedKernel.Results.Result<T> result, string what) =>
        result.IsSuccess ? result.Value : throw new InvalidOperationException($"Demo {what}: {result.Error.Code}");
}
