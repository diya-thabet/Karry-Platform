using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Modules;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Storage;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Identity.Contracts;
using Karry.Modules.Integrity.Api;
using Karry.Modules.Integrity.Contracts;
using Karry.Modules.Tenancy.Api;
using Karry.Modules.Weighbridge.Api;
using Karry.SharedKernel.Authorization;
using Karry.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>
/// Tenancy, Weighbridge, Integrity (review flags of unknown trucks), Trust and Imports (truck files) behind the real pipeline, on PostgreSQL and
/// the real roles. Every caller is a Tenant Admin except <see cref="Weighmaster"/>, <see cref="SiteManager"/> and <see cref="Controller"/>.
/// </summary>
public sealed class WeighbridgeHost : IAsyncLifetime
{
    public const string Weighmaster = "weighmaster-1";
    public const string SiteManager = "site-manager-1";
    public const string Controller = "controller-1";

    private PostgresServer? server;
    private WebApplication? app;

    public KarryDatabase Database { get; private set; } = null!;

    public HttpClient Client { get; private set; } = null!;

    /// <summary>The host's services (a scope with the tenant set calls the application services directly).</summary>
    public IServiceProvider Services => app!.Services;

    /// <summary>The imported files (trucks).</summary>
    public InMemoryObjectStore Files { get; } = new();

    /// <summary>The enrolled desks (no Identity module here): a desk's signed requests are checked against its key.</summary>
    public TestDevices Devices { get; } = new();

    /// <summary>Office accounts linked to a field account (Identity's answer for separation of duties), by subject.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, Guid> FieldAccountOf { get; } = new();

    /// <summary>Who may sign on a site (no Identity module here): everyone but the people a test turns away.</summary>
    public TestSigners Signers { get; } = new();

    /// <summary>A desk enrolled in <paramref name="tenant"/> on <paramref name="site"/>, signing its requests with the server's clock.</summary>
    public TestTablet Desk(Guid tenant, Guid site)
    {
        var desk = TestTablet.Enrolled(Client, () => DateTimeOffset.UtcNow, tenant, site);
        Devices.Add(desk);
        return desk;
    }

    /// <summary>Runs the queued import steps (validation, commit), as the worker does.</summary>
    public Task RunImportsAsync() =>
        app!.Services.GetRequiredService<Karry.BuildingBlocks.Outbox.OutboxDispatcher<Imports.Infrastructure.ImportsDbContext>>()
            .DispatchPendingAsync(100, CancellationToken.None);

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
        builder.Services.AddSingleton<IObjectStore>(Files);
        builder.Services.AddModules(builder.Configuration,
        [
            new TenancyModule(), new IntegrityModule(), new WeighbridgeModule(), new Trust.Api.TrustModule(), new Imports.Api.ImportsModule(),
            new Organization.Api.OrganizationModule(), new Materials.Api.MaterialsModule(), new Sales.Api.SalesModule(), new Verification.Api.VerificationModule(),
        ]);
        builder.Services.AddScoped<Karry.BuildingBlocks.Entitlements.ILimitGuard, NoLimits>();

        // Ports of other modules Integrity asks (Identity, FieldOps, Notifications): nobody linked, nobody took part, notices dropped.
        builder.Services.AddSingleton<IReviewers>(new LinkedReviewers(FieldAccountOf));
        builder.Services.AddSingleton<IFieldSigners>(Signers);
        builder.Services.AddSingleton<IUserNames, NoUserNames>();
        builder.Services.AddSingleton<IFlagParticipants, NoParticipants>();
        builder.Services.AddSingleton<Notifications.Contracts.INotices, NoNotices>();
        builder.Services.AddSingleton<Karry.BuildingBlocks.Devices.IDeviceDirectory>(Devices);
        builder.Services.TreatEveryoneAs(DefaultRoles.TenantAdmin, new Dictionary<string, string>
        {
            [Weighmaster] = DefaultRoles.Weighmaster,
            [SiteManager] = DefaultRoles.SiteManager,
            [Controller] = DefaultRoles.Controller,
        });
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

/// <summary>Plan limits are Billing's concern: here sites can always be created.</summary>
internal sealed class NoLimits : Karry.BuildingBlocks.Entitlements.ILimitGuard
{
    public Task<Karry.SharedKernel.Results.Error?> CheckCreateAsync(string metric, int count, CancellationToken cancellationToken) =>
        Task.FromResult<Karry.SharedKernel.Results.Error?>(null);
}

/// <summary>The desks the tests enrolled, each with its public key; every assertion ID is accepted once.</summary>
public sealed class TestDevices : Karry.BuildingBlocks.Devices.IDeviceDirectory
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Karry.BuildingBlocks.Devices.DeviceKey> keys = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> seen = new();

    public void Add(TestTablet desk)
    {
        ArgumentNullException.ThrowIfNull(desk);
        var (x, y) = desk.PublicKey;
        keys[desk.Id] = new Karry.BuildingBlocks.Devices.DeviceKey(desk.Id, desk.Site, new System.Security.Cryptography.ECPoint { X = x, Y = y }, Revoked: false);
    }

    public Task<Karry.BuildingBlocks.Devices.DeviceKey?> FindAsync(Guid deviceId, CancellationToken cancellationToken) =>
        Task.FromResult(keys.GetValueOrDefault(deviceId));

    public Task<bool> RememberAssertionAsync(Guid deviceId, string assertionId, DateTimeOffset expiresAt, CancellationToken cancellationToken) =>
        Task.FromResult(seen.TryAdd($"{deviceId:N}:{assertionId}", true));
}

/// <summary>Everyone may sign on every site, except the people turned away (deactivated, say).</summary>
public sealed class TestSigners : IFieldSigners
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, bool> refused = new();

    public void TurnAway(Guid person) => refused[person] = true;

    public Task<FieldSignerRefusal?> RefusalAsync(Guid userId, Guid siteId, CancellationToken cancellationToken) =>
        Task.FromResult(refused.ContainsKey(userId) ? new FieldSignerRefusal(FieldSignerRefusals.Deactivated, DateTimeOffset.UtcNow) : null);
}

internal sealed class LinkedReviewers(System.Collections.Concurrent.ConcurrentDictionary<string, Guid> links) : IReviewers
{
    public Task<Guid?> FieldAccountOfAsync(string subject, CancellationToken cancellationToken) =>
        Task.FromResult(links.TryGetValue(subject, out var field) ? field : (Guid?)null);
}

internal sealed class NoParticipants : IFlagParticipants
{
    public Task<bool> TookPartAsync(Guid person, IReadOnlyList<FlagSubject> related, CancellationToken cancellationToken) => Task.FromResult(false);
}

internal sealed class NoNotices : Notifications.Contracts.INotices
{
    public Task PublishAsync(System.Data.Common.DbConnection connection, System.Data.Common.DbTransaction transaction, Notifications.Contracts.Notice notice, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}

/// <summary>The tests' weighmasters are no user of Identity: flags name nobody.</summary>
internal sealed class NoUserNames : IUserNames
{
    public Task<IReadOnlyDictionary<string, string>> BySubjectAsync(IReadOnlyCollection<string> subjects, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());

    public Task<IReadOnlyDictionary<Guid, string>> ByIdAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
}
