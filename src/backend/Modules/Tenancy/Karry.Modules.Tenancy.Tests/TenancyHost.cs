using System.Collections.Concurrent;
using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Messaging;
using Karry.BuildingBlocks.Modules;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Tenancy;
using Karry.Modules.Tenancy.Api;
using Karry.SharedKernel.Authorization;
using Karry.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Tenancy.Tests;

/// <summary>
/// The Tenancy module on real PostgreSQL, migrated by the migration runner as <c>karry_owner</c> and used as
/// <c>karry_app</c>, behind the real pipeline (conventions, tenancy, idempotency) with test-issuer tokens.
/// </summary>
public sealed class TenancyHost : IAsyncLifetime
{
    public const string BaseDomain = "karry.test";

    /// <summary>Token subject of an Executive (reads, never changes settings); every other subject is a Tenant Admin.</summary>
    public const string Executive = "executive-1";

    private PostgresServer? server;
    private WebApplication? app;

    public const string SupportInbox = "support@karry.test";

    public RecordingMail Mail { get; } = new();

    /// <summary>The currency a company's stock is valued in; a company not listed holds none.</summary>
    public ConcurrentDictionary<Guid, string> ValuedIn { get; } = new();

    public KarryDatabase Database { get; private set; } = null!;

    public HttpClient Client { get; private set; } = null!;

    public IServiceProvider Services => app!.Services;

    public async ValueTask InitializeAsync()
    {
        server = await PostgresServer.StartAsync();
        Database = await server.NewKarryDatabaseAsync();

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Karry"] = Database.App,
            ["Tenancy:BaseDomain"] = BaseDomain,
            ["Support:Inbox"] = SupportInbox,
        });
        builder.Services.AddKarryApiConventions();
        builder.Services.AddSingleton<IEmailSender>(Mail);
        builder.Services.AddScoped<Contracts.ICompanyCurrencyUse>(services => new ValuedCompanies(services.GetRequiredService<ITenantContext>(), ValuedIn));
        builder.Services.AddKarryTenancy(builder.Configuration);
        builder.Services.TrustTestIssuer();
        builder.Services.AddIdempotency(Database.App);
        builder.Services.AddModules(builder.Configuration, [new TenancyModule(), new Trust.Api.TrustModule()]);
        builder.Services.TreatEveryoneAs(DefaultRoles.TenantAdmin, new Dictionary<string, string> { [Executive] = DefaultRoles.Executive });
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
