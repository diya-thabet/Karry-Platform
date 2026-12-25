using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Tenancy;
using Karry.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Karry.Host.IntegrationTests;

/// <summary>
/// The real host (every module's sync source) with two companies: North (the tablet's site) and South in company A,
/// and company B with its own tablet. Data is seeded as the modules store it; changes go through the API.
/// </summary>
public partial class SyncHost : IAsyncLifetime
{
    public const string Pin = "804613";

    private PostgresServer? server;
    private Factory? factory;

    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    public KarryDatabase Database { get; private set; } = null!;

    public HttpClient Client { get; private set; } = null!;

    public IServiceProvider Services => factory!.Services;

    public Company A { get; private set; } = null!;

    public Company B { get; private set; } = null!;

    /// <summary>The scale tickets printed, each with its verification address (the QR's, with its token).</summary>
    public RecordingTicketRenderer TicketPrints { get; } = new();

    public async ValueTask InitializeAsync()
    {
        server = await PostgresServer.StartAsync();
        Database = await server.NewKarryDatabaseAsync();
        factory = new Factory(Database.App, Clock, await StartStorageAsync(), TicketPrints);
        await MigrationRunner.MigrateAsync(factory.Services, Database.Owner, CancellationToken.None);
        await ExecuteAsync(TestCommandHandler.CreateTable);
        Client = factory.CreateClient();
        A = await CompanyAsync("sync-a");
        B = await CompanyAsync("sync-b");
    }

    /// <summary>A token of the company's Tenant Admin who just signed in (no step-up asked).</summary>
    public string Admin(Company company) => TestTokens.Create(company.AdminSubject,
        (TenantResolutionMiddleware.TenantClaim, company.Id.ToString()),
        (PermissionMiddleware.AuthTimeClaim, Clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add(IdempotencyOptions.HeaderName, Guid.NewGuid().ToString());
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await Client.SendAsync(request);
    }

    /// <summary>
    /// Starts the company's trial as Billing does on provisioning (this host has no Keycloak, so the provisioning message
    /// fails at Identity's handler before Billing's); idempotent like the handler.
    /// </summary>
    public async Task StartTrialAsync(Company company)
    {
        await using var scope = factory!.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(new SharedKernel.Tenancy.TenantId(company.Id));
        var trial = scope.ServiceProvider.GetServices<Modules.Tenancy.Contracts.ITenantProvisionedHandler>().OfType<Modules.Billing.Application.TrialOnProvisioning>().Single();
        await trial.HandleAsync(new Modules.Tenancy.Contracts.TenantSummary(new SharedKernel.Tenancy.TenantId(company.Id), company.Slug, company.Slug), CancellationToken.None);
    }

    /// <summary>A tablet of the company, enrolled on its North site (a <c>weighbridge</c> role enrols a desk).</summary>
    public async Task<TestTablet> TabletAsync(Company company, string role = "field")
    {
        var created = await SendAsync(HttpMethod.Post, $"{TestTablet.Devices}/enrollments", Admin(company), new { siteId = company.North, role });
        var code = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;
        var tablet = new TestTablet(Client, Clock.GetUtcNow);
        (await tablet.EnrollAsync(company.Slug, code)).StatusCode.Should().Be(HttpStatusCode.Created);
        return tablet;
    }

    public async Task ExecuteAsync(string sql, params object[] values)
    {
        await using var connection = new NpgsqlConnection(Database.Admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var value in values)
        {
            command.Parameters.AddWithValue(value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Moves every changed_at of the company's reference rows back by <paramref name="age"/>.</summary>
    public async Task AgeAsync(Company company, TimeSpan age)
    {
        foreach (var table in new[] { "identity.users", "assets.assets", "assets.meters", "materials.materials" })
        {
            // Table names are constants of this method.
            await ExecuteAsync($"UPDATE {table} SET changed_at = changed_at - $2 WHERE tenant_id = $1", company.Id, age);
        }
    }

    public virtual async ValueTask DisposeAsync()
    {
        Client?.Dispose();
        if (factory is not null)
        {
            await factory.DisposeAsync();
        }

        if (server is not null)
        {
            await server.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>Settings of the object storage the host uses; none here (a host with storage overrides it).</summary>
    protected virtual Task<IReadOnlyDictionary<string, string?>> StartStorageAsync() =>
        Task.FromResult<IReadOnlyDictionary<string, string?>>(new Dictionary<string, string?>());

    private sealed class Factory(string connectionString, TimeProvider clock, IReadOnlyDictionary<string, string?> settings, RecordingTicketRenderer tickets)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Karry", connectionString);
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureTestServices(services =>
            {
                services.TrustTestIssuer();
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(clock);
                TestCommandHandler.AddTo(services);
                services.RemoveAll<Karry.Modules.Documents.Application.IScaleTicketRenderer>();
                services.AddSingleton<Karry.Modules.Documents.Application.IScaleTicketRenderer>(tickets);
            });
        }
    }
}
