using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Modules;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Storage;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Assets.Api;
using Karry.Modules.Maintenance.Api;
using Karry.Modules.Tenancy.Api;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Maintenance.Tests;

/// <summary>
/// Tenancy, Assets, Maintenance and Trust behind the real pipeline, on PostgreSQL and the real roles. Every company has
/// the maintenance feature unless it is in <see cref="WithoutMaintenance"/>.
/// </summary>
public sealed class MaintenanceHost : IAsyncLifetime, IEntitlementResolver
{
    public const string Mechanic = "mechanic-1";

    public const string SiteManager = "site-manager-1";

    private PostgresServer? server;
    private WebApplication? app;

    public KarryDatabase Database { get; private set; } = null!;

    public HttpClient Client { get; private set; } = null!;

    public IServiceProvider Services => app!.Services;

    public HashSet<Guid> WithoutMaintenance { get; } = [];

    /// <summary>The machines the parts are fitted on.</summary>
    public FakeRegistry Registry { get; } = new();

    /// <summary>What the shifts say of those machines.</summary>
    public FakeField Field { get; } = new();

    public FakeNotices Notices { get; } = new();

    public FakeSites Sites { get; } = new();

    /// <summary>What Inventory says was issued to a work order.</summary>
    public FakePieces Pieces { get; } = new();

    /// <summary>The site a subject's role is on; company-wide when absent.</summary>
    public Dictionary<string, Guid> SiteOf { get; } = [];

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
        builder.Services.AddSingleton<IObjectStore>(new InMemoryObjectStore());
        builder.Services.AddSingleton<IEntitlementResolver>(this);
        builder.Services.AddModules(builder.Configuration, [new TenancyModule(), new AssetsModule(), new MaintenanceModule(), new Trust.Api.TrustModule()]);
        builder.Services.TreatEveryoneAs(DefaultRoles.TenantAdmin, new Dictionary<string, string> { [Mechanic] = DefaultRoles.Mechanic, [SiteManager] = DefaultRoles.SiteManager }, SiteOf);
        builder.Services.AddSingleton<Karry.Modules.Assets.Contracts.IAssetDirectory>(Registry);
        builder.Services.AddSingleton<Karry.Modules.Assets.Contracts.IMeterDirectory>(Registry);
        builder.Services.AddSingleton<Karry.Modules.Assets.Contracts.IMeterEvents>(Registry);
        builder.Services.AddSingleton<Karry.Modules.FieldOps.Contracts.IVerifiedUsage>(Field);
        builder.Services.AddSingleton<Karry.Modules.FieldOps.Contracts.IVerifiedSegments>(Field);
        builder.Services.AddSingleton<Karry.Modules.Organization.Contracts.IWorkingDays>(Field);
        builder.Services.AddSingleton<Karry.Modules.Organization.Contracts.ISiteDirectory>(Sites);
        builder.Services.AddSingleton<Karry.Modules.Identity.Contracts.IUserRoster, FakeRoster>();
        builder.Services.AddSingleton<Karry.Modules.Notifications.Contracts.INotices>(Notices);
        builder.Services.AddSingleton<Karry.Modules.Inventory.Contracts.IIssuedPieces>(Pieces);
        builder.Services.AddSingleton<Karry.Modules.Identity.Contracts.INoticeAudiences, FakeAudiences>();
        app = builder.Build();
        app.UseKarryApiConventions();
        app.UseKarryTenancy();
        app.UseIdempotency();
        app.MapModules();

        await MigrationRunner.MigrateAsync(app.Services, Database.Owner, CancellationToken.None);
        await app.StartAsync();
        Client = app.GetTestClient();
    }

    public ValueTask<TenantEntitlements> ResolveAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        HashSet<string> features = WithoutMaintenance.Contains(tenant.Value) ? [] : [Features.Maintenance];
        return ValueTask.FromResult(new TenantEntitlements { PlanCode = "test", PlanVersion = 1, Status = "active", Features = features, Sites = 1 });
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
