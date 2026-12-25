using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Karry.Testing;

/// <summary>An import of a company.</summary>
public sealed record TenantImport(Guid Tenant, Guid Id)
{
    /// <summary>The import's path in the API.</summary>
    internal string Path => $"/api/v1/imports/{Id}";

    /// <summary>The job's ID, as an address names it.</summary>
    public override string ToString() => Id.ToString();
}

/// <summary>
/// Drives the Excel import of a module test host through the API, as the portal does (ADR-0027): upload, the worker's
/// validation, report, preview and commit. <paramref name="runSteps"/> runs the queued import steps, as the worker does;
/// every call is made as <paramref name="subject"/> of the tenant (a Tenant Admin in the module hosts).
/// </summary>
public sealed class ImportDriver(HttpClient client, Func<Task> runSteps, string subject = "admin-1")
{
    public const string WorkbookContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>Uploads a file and runs its validation; returns the job.</summary>
    public async Task<TenantImport> ImportAsync(Guid tenant, string kind, byte[] file, CancellationToken cancellationToken)
    {
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue(WorkbookContentType);
        var upload = As(tenant, ApiCall.Post($"/api/v1/imports?kind={kind}&fileName={kind}.xlsx", content));
        var job = (await client.ReadAsync(upload, HttpStatusCode.Accepted, cancellationToken).ConfigureAwait(false)).GetProperty("id").GetGuid();
        await runSteps().ConfigureAwait(false);
        return new TenantImport(tenant, job);
    }

    /// <summary>Asks for the commit (the response is returned unread: 200, or the refusal); the worker step is not run.</summary>
    public Task<HttpResponseMessage> RequestCommitAsync(TenantImport job, CancellationToken cancellationToken) =>
        client.SendAsync(As(job.Tenant, ApiCall.Post($"{job.Path}/commit")), cancellationToken);

    /// <summary>Asks for the commit and runs it; returns the job afterwards (committed, or validated with the new issues).</summary>
    public async Task<JsonElement> CommitAsync(TenantImport job, CancellationToken cancellationToken)
    {
        await client.ReadAsync(As(job.Tenant, ApiCall.Post($"{job.Path}/commit")), HttpStatusCode.OK, cancellationToken).ConfigureAwait(false);
        await runSteps().ConfigureAwait(false);
        return await JobAsync(job, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Uploads, validates and commits a file expected to have no error; returns the committed job.</summary>
    public async Task<JsonElement> ImportAndCommitAsync(Guid tenant, string kind, byte[] file, CancellationToken cancellationToken)
    {
        var job = await ImportAsync(tenant, kind, file, cancellationToken).ConfigureAwait(false);
        var done = await CommitAsync(job, cancellationToken).ConfigureAwait(false);
        return done.GetProperty("status").GetString() == "committed"
            ? done
            : throw new InvalidOperationException($"The {kind} import was not committed: {done}");
    }

    public Task<JsonElement> JobAsync(TenantImport job, CancellationToken cancellationToken) =>
        ReadAsync(As(job.Tenant, ApiCall.Get(job.Path)), cancellationToken);

    internal Task<JsonElement> ReadAsync(ApiCall call, CancellationToken cancellationToken) =>
        client.ReadAsync(call, HttpStatusCode.OK, cancellationToken);

    internal ApiCall As(Guid tenant, ApiCall call) => call with { Token = TestTokens.ForTenant(tenant, subject) };
}
