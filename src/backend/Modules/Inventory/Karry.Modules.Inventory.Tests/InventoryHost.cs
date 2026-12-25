using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Entitlements;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Modules;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Storage;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Inventory.Api;
using Karry.Modules.Tenancy.Api;
using Karry.SharedKernel.Authorization;
using Karry.SharedKernel.Entitlements;
using Karry.SharedKernel.Tenancy;
using Karry.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Inventory.Tests;

/// <summary>
/// Tenancy, Inventory and Trust behind the real pipeline, on PostgreSQL and the real roles. A company keeps several
/// stores unless it is in <see cref="OneStorePlan"/>.
/// </summary>
public sealed class InventoryHost : IAsyncLifetime, IEntitlementResolver
{
    public const string SiteManager = "site-manager-1";

    public const string Storekeeper = "storekeeper-1";

    public const string Finance = "finance-1";

    private PostgresServer? server;
    private WebApplication? app;

    public KarryDatabase Database { get; private set; } = null!;

    public HttpClient Client { get; private set; } = null!;

    public IServiceProvider Services => app!.Services;

    public HashSet<Guid> OneStorePlan { get; } = [];

    public FakeSites Sites { get; } = new();

    public FakeUsers Users { get; } = new();

    public FakeIssueTargets Targets { get; } = new();

    public FakeTablets Tablets { get; } = new();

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
        builder.Services.AddModules(builder.Configuration, [new TenancyModule(), new InventoryModule(), new Trust.Api.TrustModule()]);
        builder.Services.TreatEveryoneAs(
            DefaultRoles.TenantAdmin,
            new Dictionary<string, string> { [SiteManager] = DefaultRoles.SiteManager, [Storekeeper] = DefaultRoles.Storekeeper, [Finance] = DefaultRoles.Finance },
            SiteOf);
        builder.Services.AddSingleton<Karry.Modules.Organization.Contracts.ISiteDirectory>(Sites);
        builder.Services.AddSingleton<Karry.Modules.Organization.Contracts.ISiteCurrencies>(Sites);
        builder.Services.AddSingleton<Karry.Modules.Maintenance.Contracts.IWorkOrderDirectory>(Targets);
        builder.Services.AddSingleton<Karry.Modules.Maintenance.Contracts.IIssuedPartCosts>(Targets);
        builder.Services.AddSingleton<Karry.Modules.Assets.Contracts.IAssetDirectory>(Targets);
        builder.Services.AddSingleton<Karry.Modules.Inventory.Contracts.IStockIssueSubscriber>(Targets);
        builder.Services.AddSingleton<Karry.Modules.Identity.Contracts.IUserNames>(Users);
        builder.Services.AddSingleton<Karry.Modules.Identity.Contracts.IUserRoster>(Users);
        builder.Services.AddSingleton<Karry.BuildingBlocks.Devices.IDeviceDirectory>(Tablets);
        builder.Services.AddSingleton<Karry.Modules.Identity.Contracts.IFieldSigners>(Tablets);
        builder.Services.AddSingleton<Karry.Modules.Identity.Contracts.IReviewers>(Tablets);
        app = builder.Build();
        app.UseKarryApiConventions();
        app.UseKarryTenancy();
        app.UseIdempotency();
        app.MapModules();
        app.MapPost("/test/opening-import", OpeningImportRoute.CommitAsync).WithMetadata(new Karry.BuildingBlocks.Tenancy.TenantRequired()).RequirePermission(Karry.Modules.Inventory.Application.InventoryPermissions.StockReceive);

        await MigrationRunner.MigrateAsync(app.Services, Database.Owner, CancellationToken.None);
        await app.StartAsync();
        Client = app.GetTestClient();
    }

    public ValueTask<TenantEntitlements> ResolveAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        HashSet<string> features = OneStorePlan.Contains(tenant.Value) ? [Features.Inventory] : [Features.Inventory, Features.InventoryMultiStore];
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
