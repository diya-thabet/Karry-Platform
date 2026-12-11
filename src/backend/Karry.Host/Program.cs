using Karry.BuildingBlocks.Api;
using Karry.BuildingBlocks.Authorization;
using Karry.BuildingBlocks.Idempotency;
using Karry.BuildingBlocks.Modules;
using Karry.BuildingBlocks.Observability;
using Karry.BuildingBlocks.Persistence;
using Karry.BuildingBlocks.Tenancy;
using Karry.Host;
using Karry.Host.Demo;
using Karry.Host.Health;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection.Extensions;

var builder = WebApplication.CreateBuilder(args);

// `Karry.Host demo-company` runs on a clock it moves to the past, so the clock goes first (ADR-0054).
var makingDemoCompany = args is ["demo-company", ..];
if (makingDemoCompany)
{
    builder.Services.AddDemoClock();
}

builder.AddKarryObservability("karry-api");

var connectionString = builder.Configuration.GetConnectionString("Karry");
if (!string.IsNullOrWhiteSpace(connectionString))
{
    // The health check uses the same pool as the modules (one pool per process, KarryDataSources).
    builder.Services.TryAddSingleton<KarryDataSources>();
    builder.Services.AddSingleton(services => services.GetRequiredService<KarryDataSources>().For(connectionString));
    builder.Services.AddIdempotency(connectionString);
}

builder.Services.AddHealthChecks()
    .AddCheck<PostgresHealthCheck>("postgres", tags: ["ready"]);

builder.Services.AddKarryApiConventions();
builder.Services.AddKarryTenancy(builder.Configuration);
builder.Services.AddKarryRateLimits(builder.Configuration, builder.Environment);
builder.Services.AddKarryReverseProxy(builder.Configuration);
builder.Services.AddOpenApi("v1", options => options.AddSensitiveFieldMarks().AddPortableLineEnds());
builder.Services.AddModules(builder.Configuration, ModuleCatalog.All);
if (makingDemoCompany)
{
    builder.Services.AddDemoGenerator();
}

var app = builder.Build();

// `Karry.Host migrate`: apply every module's migrations as the schema owner, then exit (deploy step, P1.17).
if (args is ["migrate", ..])
{
    var ownerConnectionString = app.Configuration.GetConnectionString("KarryOwner");
    if (string.IsNullOrWhiteSpace(ownerConnectionString))
    {
        await Console.Error.WriteLineAsync("ConnectionStrings:KarryOwner is required to migrate.").ConfigureAwait(false);
        return 2;
    }

    await MigrationRunner.MigrateAsync(app.Services, ownerConnectionString, CancellationToken.None).ConfigureAwait(false);

    // Ledger entries written before the audit viewer's index get their subject (ADR-0029 §1).
    IReadOnlyList<Karry.SharedKernel.Tenancy.TenantId> tenants;
    await using (var scope = app.Services.CreateAsyncScope())
    {
        tenants = await scope.ServiceProvider.GetRequiredService<Karry.Modules.Tenancy.Contracts.ITenantDirectory>().ListAsync(CancellationToken.None).ConfigureAwait(false);
    }

    var subjects = await app.Services.GetRequiredService<Karry.Modules.Trust.Application.ILedgerSubjectBackfill>().RunAsync(tenants, CancellationToken.None).ConfigureAwait(false);
    Console.WriteLine($"Audit index: {subjects} ledger entries given their subject");
    return 0;
}

// `Karry.Host seed-demo`: the two demo tenants (US-P1-TEN-01), idempotent. Never in production.
if (args is ["seed-demo", ..])
{
    if (app.Environment.IsProduction())
    {
        await Console.Error.WriteLineAsync("seed-demo is not available in production.").ConfigureAwait(false);
        return 2;
    }

    await DemoSeed.RunAsync(app.Services, CancellationToken.None).ConfigureAwait(false);
    return 0;
}

// `Karry.Host purge-demos`: erase demo companies past their date (ADR-0054); allowed in production, where they run.
if (args is ["purge-demos", ..])
{
    var owner = app.Configuration.GetConnectionString("KarryOwner");
    if (string.IsNullOrWhiteSpace(owner))
    {
        await Console.Error.WriteLineAsync("ConnectionStrings:KarryOwner is required to erase demo companies.").ConfigureAwait(false);
        return 2;
    }

    await DemoPurge.RunAsync(app.Services, owner, CancellationToken.None).ConfigureAwait(false);
    return 0;
}

// `Karry.Host demo-company`: a company of invented data with four months of history, erased after 30 days (ADR-0054).
if (makingDemoCompany)
{
    var made = await app.Services.GetRequiredService<DemoCompanyGenerator>().RunAsync(CancellationToken.None).ConfigureAwait(false);
    Console.WriteLine($"{made.Slug}: {made.Records} records in {made.Took.TotalSeconds:0.0} s");
    return 0;
}

// `Karry.Host demo-import-files [directory]`: the two Excel files of the P1.14 demo scenario (writes files only).
if (args is ["demo-import-files", .. var rest])
{
    foreach (var path in DemoImportFiles.Write(rest is [var directory, ..] ? directory : Directory.GetCurrentDirectory()))
    {
        Console.WriteLine(path);
    }

    return 0;
}

app.UseKarryReverseProxy();
app.UseKarryObservability();
app.UseKarryApiConventions();
app.UseKarryTenancy();
if (!string.IsNullOrWhiteSpace(connectionString))
{
    app.UseIdempotency();
}

// Liveness: the process is up. Readiness: dependencies are reachable.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

app.MapModules();

// The API description is published outside production (CI diffs it from P1.5; clients are generated from it).
if (!app.Environment.IsProduction())
{
    app.MapOpenApi("/openapi/{documentName}.json");
}

await app.RunAsync().ConfigureAwait(false);
return 0;

/// <summary>Entry point; public so integration tests can host the app with <c>WebApplicationFactory</c>.</summary>
public partial class Program;
