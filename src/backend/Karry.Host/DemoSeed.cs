using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Application;
using Karry.Modules.Billing.Application;
using Karry.Modules.FieldOps.Application;
using Karry.Modules.Fuel.Application;
using Karry.Modules.Identity.Application;
using Karry.Modules.Materials.Application;
using Karry.Modules.Organization.Application;
using Karry.Modules.Sales.Application;
using Karry.Modules.Tenancy.Application;
using Karry.Modules.Tenancy.Contracts;
using Karry.Modules.Tenancy.Domain;
using Karry.Modules.Weighbridge.Application;
using Karry.SharedKernel.Tenancy;

namespace Karry.Host;

/// <summary>
/// Demo data for local and demo environments: two tenants used by the isolation suite and demos, each with one user
/// per default role when Keycloak is configured (<c>Identity:Keycloak:BaseUrl</c>; password <c>Identity:DemoPassword</c>).
/// A demo tenant without a subscription (seeded before Billing existed) gets its trial here, the same way provisioning
/// starts it. Demo companies get settings (legal name, colour, currency, time zone) while they still have the defaults,
/// sites with shifts and public holidays while they have none (the sites bought are raised to match), materials with
/// their densities and machines with meters while they have none.
/// </summary>
internal static class DemoSeed
{
    public static readonly ProvisionTenant[] Tenants =
    [
        new("demo-carriere-a", "Carrière Démo A"),
        new("demo-carriere-b", "Carrière Démo B"),
    ];

    /// <summary>Demo company settings, applied while a demo tenant still has the defaults (a change made in the portal stays).</summary>
    private static readonly Dictionary<string, UpdateTenantSettings> Settings = new(StringComparer.Ordinal)
    {
        ["demo-carriere-a"] = new("Carrière Démo A SARL", "#1F4E79", "fr", "TND", "metric", "Africa/Tunis", 1),
        ["demo-carriere-b"] = new("Carrière Démo B SA", "#8A3B12", "fr", "XOF", "metric", "Africa/Conakry", 1),
    };

    private static readonly string[] Week = ["mon", "tue", "wed", "thu", "fri", "sat", "sun"];

    internal static readonly ShiftPatternInput TwoTwelves = new(
    [
        new ShiftInput("JOUR", "Jour", "06:00", "18:00", Week),
        new ShiftInput("NUIT", "Nuit", "18:00", "06:00", Week),
    ]);

    /// <summary>3 × 8 h from Monday to Saturday: the plant stops on Sundays.</summary>
    internal static readonly ShiftPatternInput ThreeEights = new(
    [
        new ShiftInput("M", "Matin", "06:00", "14:00", Week[..6]),
        new ShiftInput("A", "Après-midi", "14:00", "22:00", Week[..6]),
        new ShiftInput("N", "Nuit", "22:00", "06:00", Week[..6]),
    ]);

    internal static readonly DemoHoliday[] Tunisia =
    [
        new(1, 1, "Jour de l’an"), new(3, 20, "Fête de l’indépendance"), new(4, 9, "Journée des martyrs"), new(5, 1, "Fête du travail"),
        new(7, 25, "Fête de la République"), new(8, 13, "Fête de la femme"), new(10, 15, "Fête de l’évacuation"), new(12, 17, "Fête de la révolution"),
    ];

    private static readonly DemoHoliday[] Guinea =
    [
        new(1, 1, "Jour de l’an"), new(5, 1, "Fête du travail"), new(5, 25, "Journée de l’Afrique"), new(8, 15, "Assomption"),
        new(10, 2, "Fête de l’indépendance"), new(11, 1, "Toussaint"), new(12, 25, "Noël"),
    ];

    /// <summary>
    /// Demo sites (US-P1-ORG-01/02). Company A: a quarry on 2 × 12 h with its boundary and a sand-washing plant on 3 × 8 h;
    /// company B: one quarry. Holidays are fixed-date ones only (movable feasts are left to the company). Locations are
    /// illustrative.
    /// </summary>
    /// <summary>The site of each demo company that gets a diesel tank (P3.9).</summary>
    private static readonly Dictionary<string, string> FuelSites = new(StringComparer.Ordinal)
    {
        ["demo-carriere-a"] = "CAR-NORD",
        ["demo-carriere-b"] = "CAR-KAK",
    };

    private static readonly Dictionary<string, DemoSite[]> Sites = new(StringComparer.Ordinal)
    {
        ["demo-carriere-a"] =
        [
            new(new SiteInput("CAR-NORD", "Carrière Nord", "quarry", new AddressInput("Route de Mornag km 14", "Mornag", "Ben Arous", "2090", "TN"),
                new LocationInput(36.609, 10.32),
                [[[10.315, 36.605], [10.325, 36.605], [10.325, 36.613], [10.315, 36.613], [10.315, 36.605]]], "Africa/Tunis", null), TwoTwelves, Tunisia),
            new(new SiteInput("LAV-SUD", "Laverie de sable Sud", "sand-washing", new AddressInput("Zone industrielle", "Zaghouan", "Zaghouan", "1100", "TN"),
                new LocationInput(36.402, 10.143), null, "Africa/Tunis", null), ThreeEights, Tunisia),
        ],
        ["demo-carriere-b"] =
        [
            new(new SiteInput("CAR-KAK", "Carrière de Kakoulima", "quarry", new AddressInput("Route de Dubréka", "Dubréka", "Kindia", null, "GN"),
                new LocationInput(9.79, -13.43), null, "Africa/Conakry", null), TwoTwelves, Guinea),
        ],
    };

    /// <summary>
    /// Demo materials (US-P1-AST-04) with densities from 1 January. Company A: limestone and the products of its quarry and
    /// sand-washing plant; company B: granite. Values are typical ones within the formula handbook's ranges (draft until
    /// the domain expert signs it off), not measurements.
    /// </summary>
    private static readonly Dictionary<string, MaterialInput[]> Materials = new(StringComparer.Ordinal)
    {
        ["demo-carriere-a"] =
        [
            new("CAL-BRUT", "Calcaire abattu", "raw-rock", new DensityInput(2.56m, 1.60m, null, 0.02m), null),
            new("0/31.5", "Grave non traitée 0/31.5", "product", new DensityInput(null, 1.65m, 2.20m, 0.04m), null),
            new("G-4/6", "Gravillon 4/6", "product", new DensityInput(null, 1.50m, null, 0.01m), null),
            new("S-0/4", "Sable lavé 0/4", "product", new DensityInput(null, 1.55m, 1.80m, 0.08m), null),
        ],
        ["demo-carriere-b"] =
        [
            new("GRA-BRUT", "Granite abattu", "raw-rock", new DensityInput(2.65m, 1.70m, null, 0.01m), null),
            new("0/31.5", "Grave 0/31.5", "product", new DensityInput(null, 1.70m, 2.25m, 0.03m), null),
        ],
    };

    private static readonly Dictionary<string, decimal> Hours = new(StringComparer.Ordinal) { ["hours"] = 9.5m };
    private static readonly Dictionary<string, decimal> HoursAndKm = new(StringComparer.Ordinal) { ["hours"] = 10.5m, ["km"] = 86.4m };
    private static readonly Dictionary<string, decimal> Km = new(StringComparer.Ordinal) { ["km"] = 142.0m };

    /// <summary>
    /// Demo machines (P1.13) with their meters at plausible values on their acquisition date, then one reading an hour
    /// ago. Company A: the quarry's loading, hauling, drilling and crushing fleet and the washing plant; company B: a
    /// smaller quarry fleet. Makes and models are common ones in the region; serials and plates are invented.
    /// </summary>
    private static readonly Dictionary<string, DemoAsset[]> Assets = new(StringComparer.Ordinal)
    {
        ["demo-carriere-a"] =
        [
            Machine("CAR-NORD", "PEL-01", "Pelle Caterpillar 336", "excavator", "Caterpillar", "336", "CAT0336GXBR01234", null, 2019, Hours, ("hours", 9850.0m)),
            Machine("CAR-NORD", "CHG-01", "Chargeuse Volvo L150H", "wheel-loader", "Volvo", "L150H", "VCEL150HE00123456", null, 2020, Hours, ("hours", 7420.0m)),
            Machine("CAR-NORD", "TOMB-01", "Tombereau Komatsu HD465", "haul-truck", "Komatsu", "HD465-8", "KMTHD465K20456", "152 TU 3245", 2018, HoursAndKm,
                ("hours", 12310.5m), ("km", 186420.0m)),
            Machine("CAR-NORD", "FOR-01", "Foreuse Epiroc SmartROC T35", "drill-rig", "Epiroc", "SmartROC T35", "TMG21SRT35009", null, 2021, Hours, ("hours", 5230.0m)),
            Machine("CAR-NORD", "CON-01", "Concasseur à mâchoires C106", "crusher-jaw", "Metso", "C106", "C106-2017-0451", null, 2017, Hours, ("hours", 21540.0m)),
            Machine("LAV-SUD", "LAV-01", "Laveur à vis", "washer", "CDE", "ScrewWash", null, null, 2022, Hours, ("hours", 8120.0m)),
            Machine("LAV-SUD", "CRB-01", "Crible 3 étages", "screen", "Metso", "ES303", "ES303-22-0198", null, 2022, Hours, ("hours", 8095.5m)),
            Machine("LAV-SUD", "VL-01", "Pick-up Toyota Hilux", "light-vehicle", "Toyota", "Hilux", "AHTKB3CD702345678", "203 TU 7781", 2021, Km, ("km", 98450.0m)),
        ],
        ["demo-carriere-b"] =
        [
            Machine("CAR-KAK", "PEL-01", "Pelle Komatsu PC350", "excavator", "Komatsu", "PC350LC-8", "KMTPC350A61234", null, 2016, Hours, ("hours", 18760.0m)),
            Machine("CAR-KAK", "CHG-01", "Chargeuse Caterpillar 966", "wheel-loader", "Caterpillar", "966M", "CAT0966MKXR00456", null, 2018, Hours, ("hours", 14230.5m)),
            Machine("CAR-KAK", "TOMB-01", "Tombereau Volvo A40G", "haul-truck", "Volvo", "A40G", "VCE0A40GL00321", "RC-4521-A", 2019, HoursAndKm,
                ("hours", 10980.0m), ("km", 152300.0m)),
        ],
    };

    /// <summary>
    /// Demo weighbridge data (P3.5 slice 9a, the desk's browser tests): company B sells its 0/31.5 per tonne at CAR-KAK to
    /// one customer, and two trucks come to its weighbridge. Prices and plates are invented.
    /// </summary>
    private static readonly Dictionary<string, (DemoSale Sale, TruckInput[] Trucks)> Weighbridge = new(StringComparer.Ordinal)
    {
        ["demo-carriere-b"] = (new DemoSale("CAR-KAK", "0/31.5", "XOF", 95_000m),
        [
            new TruckInput("RC-2741-B", HaulerId: null, new TareInput(14_250m, new DateOnly(2026, 1, 15), "weighed"), MaxPayloadKg: 26_000m, Axles: "3"),
            new TruckInput("RC-3315-C", HaulerId: null, new TareInput(12_800m, new DateOnly(2026, 1, 15), "weighed"), MaxPayloadKg: 22_000m, Axles: "2+3"),
        ]),
    };

    /// <summary>A machine acquired on 1 March of its year, with its meters at the given values on that date.</summary>
    private static DemoAsset Machine(
        string site, string code, string name, string type, string make, string model, string? serial, string? plate, int year,
        Dictionary<string, decimal> worked, params (string Kind, decimal Initial)[] meters)
    {
        var acquired = new DateOnly(year, 3, 1);
        return new DemoAsset(
            site,
            new AssetInput(code, name, type, make, model, serial, plate, year, acquired, null, [.. meters.Select(m => new MeterInput(m.Kind, m.Initial, acquired))]),
            worked);
    }

    /// <summary>Local-only default (meets the realm's 12-character policy); never used outside seed-demo.</summary>
    public const string DemoPassword = "karry-demo-local-only";

    /// <summary>
    /// Demo Karry operators (ADR-0029 §5): one to show the console, one for the browser tests (each enrols its own
    /// authenticator at its first sign-in, so the two never share a second factor).
    /// </summary>
    public static readonly (string Email, string FirstName, string LastName)[] Operators =
    [
        ("operator@karry.test", "Demo", "Operator"),
        ("e2e-operator@karry.test", "E2E", "Operator"),
    ];

    /// <summary>The sales data and the trucks of a demo company's weighbridge, each through its module as a Tenant Admin named seed-demo.</summary>
    private static async Task SeedWeighbridgeAsync(IServiceProvider services, TenantId tenant, (DemoSale Sale, TruckInput[] Trucks) desk, CancellationToken cancellationToken)
    {
        await using (var sales = services.CreateAsyncScope())
        {
            DemoCaller.ActAsTenantAdmin(sales.ServiceProvider, tenant);
            var seeded = await sales.ServiceProvider.GetRequiredService<DemoSalesSeeder>().SeedAsync(desk.Sale, cancellationToken).ConfigureAwait(false);
            Console.WriteLine($"{tenant}: {seeded} demo sales record(s) created");
        }

        await using var trucks = services.CreateAsyncScope();
        var registered = await trucks.ServiceProvider.GetRequiredService<DemoTrucksSeeder>().SeedAsync(tenant, desk.Trucks, cancellationToken).ConfigureAwait(false);
        Console.WriteLine($"{tenant}: {registered} demo truck(s) registered");
    }

    /// <summary>What one demo company is made of.</summary>
    internal sealed record DemoCompanyData(
        UpdateTenantSettings Settings, DemoSite[] Sites, MaterialInput[] Materials, DemoAsset[] Assets, string? FuelSite, (DemoSale Sale, TruckInput[] Trucks)? Desk = null, int ExtraAssets = 0);

    /// <summary>
    /// Provisions a demo company and fills it, each part through its own module as a Tenant Admin named seed-demo: settings,
    /// the trial and the sites bought, sites, materials, machines, checklists, the diesel tank and the weighbridge desk.
    /// </summary>
    internal static async Task<TenantId> SeedCompanyAsync(IServiceProvider services, ProvisionTenant tenant, DemoCompanyData data, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<ProvisionTenantHandler>()
            .HandleAsync(tenant, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"Demo tenant {tenant.Slug}: {result.Error.Code}");
        }

        var id = new TenantId(result.Value.Id);
        await using (var settings = services.CreateAsyncScope())
        {
            settings.ServiceProvider.GetRequiredService<ITenantContext>().Set(id);
            var current = await settings.ServiceProvider.GetRequiredService<ITenantSettingsStore>().FindAsync(id, cancellationToken).ConfigureAwait(false);
            if (current is { SettingsChangedAt: null })
            {
                var applied = await settings.ServiceProvider.GetRequiredService<TenantSettingsOperations>()
                    .UpdateAsync(id, new SettingsChange(data.Settings, "seed-demo"), cancellationToken).ConfigureAwait(false);
                if (!applied.IsSuccess)
                {
                    throw new InvalidOperationException($"Demo tenant {tenant.Slug} settings: {applied.Error.Code}");
                }
            }
        }

        await using (var billing = services.CreateAsyncScope())
        {
            billing.ServiceProvider.GetRequiredService<ITenantContext>().Set(id);
            await billing.ServiceProvider.GetServices<ITenantProvisionedHandler>().OfType<TrialOnProvisioning>().Single()
                .HandleAsync(new TenantSummary(id, tenant.Slug, tenant.Name), cancellationToken).ConfigureAwait(false);

            // The demo sites must be bought, as a customer would (ADR-0024: the sites meter counts against them).
            // Demo:ExtraAssets buys machines beyond the plan the same way (the load suite's shift change registers
            // one machine per tablet: 300, tests/load/shift-change.js).
            var subscriptions = billing.ServiceProvider.GetRequiredService<SubscriptionOperations>();
            var terms = (await subscriptions.CurrentAsync(cancellationToken).ConfigureAwait(false))!.Terms;
            var extraAssets = Math.Max(Math.Max(terms.ExtraAssets, data.ExtraAssets), billing.ServiceProvider.GetRequiredService<IConfiguration>().GetValue("Demo:ExtraAssets", 0));
            if (terms.Sites < data.Sites.Length || terms.ExtraAssets < extraAssets)
            {
                var bought = await subscriptions.ChangeAsync(
                    new ChangeSubscription(terms.PlanCode, terms.PlanVersion, PlanPriceDto.PeriodName(terms.Period), Math.Max(terms.Sites, data.Sites.Length), extraAssets,
                        terms.AddOns, terms.ExtraFeatures, terms.LimitOverrides),
                    actor: "seed-demo", cancellationToken).ConfigureAwait(false);
                if (!bought.IsSuccess)
                {
                    throw new InvalidOperationException($"Demo tenant {tenant.Slug} sites: {bought.Error.Code}");
                }
            }
        }

        await using (var organization = services.CreateAsyncScope())
        {
            var seeded = await organization.ServiceProvider.GetRequiredService<DemoSitesSeeder>()
                .SeedAsync(id, data.Sites, cancellationToken).ConfigureAwait(false);
            Console.WriteLine($"{tenant.Slug}: {seeded} demo site(s) created");
        }

        await using (var catalogue = services.CreateAsyncScope())
        {
            var seeded = await catalogue.ServiceProvider.GetRequiredService<DemoMaterialsSeeder>()
                .SeedAsync(id, data.Materials, cancellationToken).ConfigureAwait(false);
            Console.WriteLine($"{tenant.Slug}: {seeded} demo material(s) created");
        }

        await using (var fleet = services.CreateAsyncScope())
        {
            var seeded = await fleet.ServiceProvider.GetRequiredService<DemoAssetsSeeder>()
                .SeedAsync(id, data.Assets, cancellationToken).ConfigureAwait(false);
            Console.WriteLine($"{tenant.Slug}: {seeded} demo machine(s) created");
        }

        await using (var checks = services.CreateAsyncScope())
        {
            var seeded = await checks.ServiceProvider.GetRequiredService<DemoChecklistsSeeder>().SeedAsync(id, cancellationToken).ConfigureAwait(false);
            Console.WriteLine($"{tenant.Slug}: {seeded} demo pre-start checklist(s) published");
        }

        if (data.FuelSite is not null)
        {
            await using var fuel = services.CreateAsyncScope();
            DemoCaller.ActAsTenantAdmin(fuel.ServiceProvider, id);
            var seeded = await fuel.ServiceProvider.GetRequiredService<DemoFuelSeeder>().SeedAsync(data.FuelSite, cancellationToken).ConfigureAwait(false);
            Console.WriteLine($"{tenant.Slug}: {seeded} demo fuel tank(s) created");
        }

        if (data.Desk is { } desk)
        {
            await SeedWeighbridgeAsync(services, id, desk, cancellationToken).ConfigureAwait(false);
        }

        return id;
    }

    public static async Task RunAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        foreach (var tenant in Tenants)
        {
            var desk = Weighbridge.TryGetValue(tenant.Slug, out var found) ? found : ((DemoSale, TruckInput[])?)null;
            var data = new DemoCompanyData(Settings[tenant.Slug], Sites[tenant.Slug], Materials[tenant.Slug], Assets[tenant.Slug], FuelSites[tenant.Slug], desk);
            var id = await SeedCompanyAsync(services, tenant, data, cancellationToken).ConfigureAwait(false);
            if (HasKeycloak(services))
            {
                await using var users = services.CreateAsyncScope();
                var created = await users.ServiceProvider.GetRequiredService<DemoUsersSeeder>().SeedAsync(id, PasswordOf(services), cancellationToken).ConfigureAwait(false);
                Console.WriteLine($"{tenant.Slug}: {created} demo user(s) created");
            }
            else
            {
                Console.WriteLine($"{tenant.Slug}: Identity:Keycloak:BaseUrl not set, no demo users");
            }
        }

        if (HasKeycloak(services))
        {
            await SeedOperatorsAsync(services, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task SeedOperatorsAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var operators = services.GetRequiredService<IDemoOperatorAccounts>();
        foreach (var (email, firstName, lastName) in Operators)
        {
            await operators.EnsureOperatorAsync(new DemoOperator(email, firstName, lastName, PasswordOf(services)), cancellationToken).ConfigureAwait(false);
            Console.WriteLine($"operator {email}: ready (second factor enrolled at the first sign-in)");
        }
    }

    private static bool HasKeycloak(IServiceProvider services) =>
        !string.IsNullOrWhiteSpace(services.GetRequiredService<IConfiguration>()["Identity:Keycloak:BaseUrl"]);

    private static string PasswordOf(IServiceProvider services) => services.GetRequiredService<IConfiguration>()["Identity:DemoPassword"] ?? DemoPassword;
}
