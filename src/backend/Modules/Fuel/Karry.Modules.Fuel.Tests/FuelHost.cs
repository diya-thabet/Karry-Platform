using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Modules;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Fuel.Api;
using Karry.Modules.Organization.Api;
using Karry.Modules.Tenancy.Api;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Results;
using Karry.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Fuel.Tests;

/// <summary>Plan limits are Billing's concern, tested there: here sites can always be created.</summary>
internal sealed class NoLimits : ILimitGuard
{
    public Task<Error?> CheckCreateAsync(string metric, int count, CancellationToken cancellationToken) => Task.FromResult<Error?>(null);
}

/// <summary>
/// Tenancy, Organization (sites), Trust and Fuel behind the real pipeline, on PostgreSQL and the real roles. Every caller
/// is a Tenant Admin except <see cref="SiteManager"/> (on the site <see cref="SiteOf"/> gives) and
/// <see cref="Attendant"/> (same).
/// </summary>
public sealed class FuelHost : IAsyncLifetime
{
    public const string SiteManager = "site-manager-1";
    public const string Attendant = "attendant-1";

    private PostgresServer? server;
    private WebApplication? app;

    public KarryDatabase Database { get; private set; } = null!;

    public HttpClient Client { get; private set; } = null!;

    /// <summary>The host's services (a scope with the tenant set runs a sync handler).</summary>
    public IServiceProvider Services => app!.Services;

    /// <summary>The enrolled tablets (no Identity module here): a tablet's signed requests are checked against its key.</summary>
    public TestDevices Devices { get; } = new();

    /// <summary>Who may sign on a site (no Identity module here): everyone but the people a test turns away.</summary>
    public TestSigners Signers { get; } = new();

    /// <summary>Office accounts linked to field accounts (no Identity module here).</summary>
    public TestReviewers Reviewers { get; } = new();

    /// <summary>The machines (no Assets module here).</summary>
    public TestAssets Assets { get; } = new();

    public TestIntegrity Integrity { get; } = new();

    public TestSiteHours Hours { get; } = new();

    public TestShiftReadings Shifts { get; } = new();

    /// <summary>A tablet enrolled in <paramref name="tenant"/> on <paramref name="site"/>.</summary>
    internal Tablet Tablet(Guid tenant, Guid site)
    {
        var device = TestTablet.Enrolled(Client, () => DateTimeOffset.UtcNow, tenant, site);
        Devices.Add(device);
        return new Tablet(this, device, tenant);
    }

    /// <summary>The site of each site-scoped caller, set by the test once it has created it.</summary>
    public Dictionary<string, Guid> SiteOf { get; } = new(StringComparer.Ordinal);

    public async ValueTask InitializeAsync()
    {
        server = await PostgresServer.StartAsync();
        Database = await server.NewKarryDatabaseAsync();

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Karry"] = Database.App });
        builder.Services.AddKarryApiConventions();
        builder.Services.AddKarryTenancy(builder.Configuration);
        builder.Services.TrustTestIssuer();
        builder.Services.AddIdempotency(Database.App);
        builder.Services.AddModules(builder.Configuration, [new TenancyModule(), new OrganizationModule(), new Trust.Api.TrustModule(), new FuelModule()]);
        builder.Services.AddScoped<ILimitGuard, NoLimits>();
        builder.Services.AddSingleton<Karry.BuildingBlocks.Devices.IDeviceDirectory>(Devices);
        builder.Services.AddSingleton<Karry.Modules.Identity.Contracts.IFieldSigners>(Signers);
        builder.Services.AddSingleton<Karry.Modules.Assets.Contracts.IAssetDirectory>(Assets);
        builder.Services.AddSingleton<Karry.Modules.Integrity.Contracts.IIntegrityFlags>(Integrity);
        builder.Services.AddSingleton<Karry.Modules.Organization.Contracts.ISiteHours>(Hours);
        builder.Services.AddSingleton<Karry.Modules.FieldOps.Contracts.IShiftMeterReadings>(Shifts);
        builder.Services.AddSingleton<Karry.Modules.Assets.Contracts.IMeterDirectory, TestMeters>();
        builder.Services.AddSingleton<Karry.Modules.Assets.Contracts.IMeterEvents, TestMeterEvents>();
        builder.Services.AddSingleton<Karry.Modules.Identity.Contracts.IReviewers>(Reviewers);
        var roles = new Dictionary<string, string> { [SiteManager] = DefaultRoles.SiteManager, [Attendant] = DefaultRoles.FuelAttendant };
        builder.Services.TreatEveryoneAs(DefaultRoles.TenantAdmin, roles, SiteOf);
        app = builder.Build();
        app.UseKarryApiConventions();
        app.UseKarryTenancy();
        app.UseIdempotency();
        app.MapModules();

        await MigrationRunner.MigrateAsync(app.Services, Database.Owner, CancellationToken.None);
        await app.StartAsync();
        Client = app.GetTestClient();
    }

    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();
        if (app is not null)
        {
            await app.DisposeAsync();
        }

        if (server is not null)
        {
            await server.DisposeAsync();
        }
    }
}
